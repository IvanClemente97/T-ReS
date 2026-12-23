using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Net;
using System.Net.Sockets;
using System.Threading;
using System.Threading.Tasks;
using TReS.Domain;
using TReS.Telemetry;

namespace TReS.Adapters.F1;

/// <summary>Receives F1 25 and F1 25: 2026 Season Pack UDP packets; the packet format is detected from each header.</summary>
public sealed class F1UdpTelemetryAdapter : ITelemetryAdapter
{
    private readonly int _port;
    private readonly TimeSpan _maximumAge;
    private readonly LatestSnapshotStore _snapshotStore = new();
    private UdpClient? _udp;
    private CancellationTokenSource? _lifetime;
    private Task? _receiveTask;
    private F1SessionPacket? _session;
    private F1ParticipantsPacket? _participants;
    private F1LapDataPacket? _lapData;
    private F1MotionPacket? _motion;
    private DateTimeOffset _motionReceived;
    private F1EventPacket? _fastestLap;
    private DateTimeOffset _fastestLapReceived;
    private DateTimeOffset _lapDataReceived;
    private ulong? _activeSessionUid;
    private ushort? _activeFormat;
    private int _packetsReceived;
    private int _packetsRejected;
    private string? _lastError;
    private long _lastPacketAtTicks;
    private readonly Dictionary<byte, uint> _bestLapMillisecondsByCar = new();
    private F1CarTelemetryPacket? _carTelemetry;
    private DateTimeOffset _carTelemetryReceived;
    private F1CarStatusPacket? _carStatus;
    private F1CarSetupsPacket? _carSetups;
    private F1CarDamagePacket? _carDamage;
    private DateTimeOffset _carDamageReceived;
    private DateTimeOffset _carStatusReceived;
    private readonly Dictionary<byte, F1SessionHistoryPacket> _historyByCar = new();
    private readonly List<SessionEventRecord> _events = new();
    private F1FinalClassificationPacket? _finalClassification;
    private F1TyreSetsPacket? _playerTyreSets;
    private readonly List<TimeSpan> _playerLapHistory = new();
    private byte? _playerHistoryIndex;
    private int? _lastPlayerCompletedLaps;
    private readonly PacketDiagnostics _diagnostics = new();

    /// <summary>
    /// Per-PacketId reception counters (received/rejected, last size and age),
    /// detected UDP format and last rejection reason. This is what lets a
    /// screenshot from a real session say exactly what the game sent instead
    /// of leaving us guessing why the map or the deltas are missing.
    /// </summary>
    private sealed class PacketDiagnostics
    {
        public readonly object Gate = new();
        public readonly Dictionary<byte, long> Received = new();
        public readonly Dictionary<byte, long> Rejected = new();
        public readonly Dictionary<byte, int> LastSize = new();
        public readonly Dictionary<byte, DateTimeOffset> LastAt = new();
        public ushort? Format;
        public byte? SessionType;
        public sbyte? TrackId;
        public string? LastRejection;
        public long DeltaSentinels;
        public long DeltaValues;
    }

    public F1UdpTelemetryAdapter(int port = 20777, TimeSpan? maximumAge = null)
    {
        if (port is < 1 or > 65535)
            throw new ArgumentOutOfRangeException(nameof(port));
        _port = port;
        _maximumAge = maximumAge ?? TimeSpan.FromSeconds(2);
        if (_maximumAge <= TimeSpan.Zero)
            throw new ArgumentOutOfRangeException(nameof(maximumAge));
    }

    public string SimulatorId => "f1";
    public string DisplayName => "F1 25 / 2026 Season Pack (formatos 2023-2026)";
    public AdapterConnectionState State { get; private set; } = AdapterConnectionState.Disconnected;
    public long PacketsReceived => Volatile.Read(ref _packetsReceived);
    public long PacketsRejected => Volatile.Read(ref _packetsRejected);
    public string? LastError => Volatile.Read(ref _lastError);
    public string? DetailDiagnostics => BuildDetailDiagnostics();
    public DateTimeOffset? LastPacketAt => ReadTimestamp(ref _lastPacketAtTicks);

    public Task StartAsync(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (_udp is not null)
            return Task.CompletedTask;

        State = AdapterConnectionState.Connecting;
        try
        {
            var udp = new UdpClient(new IPEndPoint(IPAddress.Any, _port));
            var lifetime = new CancellationTokenSource();
            _udp = udp;
            _lifetime = lifetime;
            State = AdapterConnectionState.Connected;
            _receiveTask = ReceiveLoopAsync(udp, lifetime.Token);
            return Task.CompletedTask;
        }
        catch (Exception ex) when (ex is SocketException or ArgumentException)
        {
            Volatile.Write(ref _lastError, ex.Message);
            State = AdapterConnectionState.Faulted;
            throw;
        }
    }

    public ValueTask<SessionSnapshot?> ReadLatestAsync(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return ValueTask.FromResult(
            _snapshotStore.TryGetLatest(SimulatorId, DateTimeOffset.UtcNow, _maximumAge, out var snapshot)
                ? snapshot
                : null);
    }

    public async Task StopAsync(CancellationToken cancellationToken)
    {
        var lifetime = Interlocked.Exchange(ref _lifetime, null);
        var udp = Interlocked.Exchange(ref _udp, null);
        lifetime?.Cancel();
        udp?.Close();

        var receiveTask = Interlocked.Exchange(ref _receiveTask, null);
        if (receiveTask is not null)
            await receiveTask.WaitAsync(cancellationToken).ConfigureAwait(false);

        lifetime?.Dispose();
        State = AdapterConnectionState.Disconnected;
    }

    public async ValueTask DisposeAsync()
    {
        await StopAsync(CancellationToken.None).ConfigureAwait(false);
    }

    private async Task ReceiveLoopAsync(UdpClient udp, CancellationToken cancellationToken)
    {
        try
        {
            while (!cancellationToken.IsCancellationRequested)
            {
                var datagram = await udp.ReceiveAsync(cancellationToken).ConfigureAwait(false);
                Interlocked.Increment(ref _packetsReceived);
                Interlocked.Exchange(ref _lastPacketAtTicks, DateTimeOffset.UtcNow.UtcDateTime.Ticks);
                ProcessPacket(datagram.Buffer);
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
        }
        catch (ObjectDisposedException) when (cancellationToken.IsCancellationRequested)
        {
        }
        catch (SocketException) when (cancellationToken.IsCancellationRequested)
        {
        }
        catch (Exception ex)
        {
            Volatile.Write(ref _lastError, ex.Message);
            State = AdapterConnectionState.Faulted;
        }
    }

    private static DateTimeOffset? ReadTimestamp(ref long ticks)
    {
        var value = Interlocked.Read(ref ticks);
        return value == 0 ? null : new DateTimeOffset(value, TimeSpan.Zero);
    }

    private void ProcessPacket(byte[] payload)
    {
        if (!F1UdpPacketParser.TryGetPacketId(payload, out var packetId))
        {
            Interlocked.Increment(ref _packetsRejected);
            lock (_diagnostics.Gate)
                _diagnostics.LastRejection = $"datagrama de {payload.Length} B sin cabecera legible";
            return;
        }

        var now = DateTimeOffset.UtcNow;
        lock (_diagnostics.Gate)
        {
            _diagnostics.Received[packetId] = _diagnostics.Received.GetValueOrDefault(packetId) + 1;
            _diagnostics.LastSize[packetId] = payload.Length;
            _diagnostics.LastAt[packetId] = now;
            if (payload.Length >= 2)
                _diagnostics.Format = (ushort)(payload[0] | (payload[1] << 8));
        }

        if (packetId is not (0 or 1 or 2 or 3 or 4 or 5 or 6 or 7 or 8 or 10 or 11 or 12))
            return;

        if (!F1UdpPacketParser.TryParse(payload, out var packet, out var rejectionReason) || packet is null)
        {
            Interlocked.Increment(ref _packetsRejected);
            lock (_diagnostics.Gate)
            {
                _diagnostics.Rejected[packetId] = _diagnostics.Rejected.GetValueOrDefault(packetId) + 1;
                var expected = _diagnostics.Format is ushort format
                    ? F1UdpPacketParser.ExpectedSize(format, packetId)
                    : null;
                _diagnostics.LastRejection =
                    $"id {packetId} de {payload.Length} B" +
                    (expected is int size ? $" (esperados {size} B)" : string.Empty) +
                    $": {rejectionReason}";
            }

            return;
        }

        EnsureSession(packet.Header);
        switch (packet)
        {
            case F1SessionPacket session:
                _session = session;
                lock (_diagnostics.Gate)
                {
                    _diagnostics.SessionType = session.SessionType;
                    _diagnostics.TrackId = session.TrackId;
                }

                break;
            case F1ParticipantsPacket participants:
                _participants = participants;
                break;
            case F1MotionPacket motion:
                _motion = motion;
                _motionReceived = now;
                break;
            case F1LapDataPacket lapData:
                _lapData = lapData;
                _lapDataReceived = now;
                lock (_diagnostics.Gate)
                {
                    foreach (var car in lapData.Cars)
                    {
                        if (car.CarPosition == 0)
                            continue;
                        if (car.DeltaToLeaderMilliseconds is null && car.CarPosition > 1)
                            _diagnostics.DeltaSentinels++;
                        else if (car.DeltaToLeaderMilliseconds is not null)
                            _diagnostics.DeltaValues++;
                    }
                }

                TrackPlayerLapCompletion(lapData);
                break;
            case F1CarSetupsPacket carSetups:
                // Cached per Session UID like Session/Participants: the
                // setup only changes in the garage or at a pit stop, and
                // the game does not guarantee a high send rate for it.
                _carSetups = carSetups;
                break;
            case F1CarTelemetryPacket carTelemetry:
                _carTelemetry = carTelemetry;
                _carTelemetryReceived = now;
                break;
            case F1CarDamagePacket carDamage:
                _carDamage = carDamage;
                _carDamageReceived = now;
                break;
            case F1CarStatusPacket carStatus:
                _carStatus = carStatus;
                _carStatusReceived = now;
                break;
            case F1SessionHistoryPacket history:
                _historyByCar[history.CarIndex] = history;
                if (history.BestLapTimeMilliseconds is uint bestLap)
                    _bestLapMillisecondsByCar[history.CarIndex] = bestLap;
                if (history.CarIndex == history.Header.PlayerCarIndex)
                {
                    // Session History is authoritative for the player's lap
                    // history: it replaces the detected list wholesale, so a
                    // lap seen by both paths never appears twice and a
                    // flashback that rewrites history is reflected as-is.
                    _playerHistoryIndex = history.CarIndex;
                    _playerLapHistory.Clear();
                    foreach (var lap in history.CompletedLaps)
                        _playerLapHistory.Add(TimeSpan.FromMilliseconds(lap.LapTimeMilliseconds));
                }

                break;
            case F1EventPacket sessionEvent:
                // Buttons fire constantly and carry no session meaning.
                if (sessionEvent.EventCode != "BUTN")
                {
                    _events.Add(F1SnapshotMapper.ToSessionEvent(sessionEvent, NameOfCar));
                    if (_events.Count > 500)
                        _events.RemoveRange(0, _events.Count - 500);
                }

                if (sessionEvent.EventCode == "FTLP" && sessionEvent.LapTimeSeconds is > 0)
                {
                    _fastestLap = sessionEvent;
                    _fastestLapReceived = now;
                }

                break;
            case F1FinalClassificationPacket finalClassification:
                _finalClassification = finalClassification;
                break;
            case F1TyreSetsPacket tyreSets when tyreSets.CarIndex == tyreSets.Header.PlayerCarIndex:
                _playerTyreSets = tyreSets;
                break;
        }

        TryPublishSnapshot(now);
    }

    private string? NameOfCar(byte index) =>
        _participants?.Participants.FirstOrDefault(p => p.Index == index)?.Name;

    private string BuildDetailDiagnostics()
    {
        lock (_diagnostics.Gate)
        {
            if (_diagnostics.Received.Count == 0)
                return "F1: aún no llega ningún paquete UDP (revisa formato 2025/2026, IP 127.0.0.1 y puerto 20777 en el juego)";

            var now = DateTimeOffset.UtcNow;
            var builder = new StringBuilder();
            builder.Append(CultureInfo.InvariantCulture,
                $"F1 formato {_diagnostics.Format?.ToString(CultureInfo.InvariantCulture) ?? "?"}");
            if (_diagnostics.SessionType is byte sessionType)
                builder.Append(CultureInfo.InvariantCulture, $" · sesión tipo {sessionType}");
            if (_diagnostics.TrackId is sbyte trackId)
                builder.Append(CultureInfo.InvariantCulture, $" · circuito id {trackId}");
            builder.Append(" · paquetes:");
            foreach (var id in new byte[] { 0, 1, 2, 3, 4, 5, 6, 7, 8, 10, 11, 12 })
            {
                var received = _diagnostics.Received.GetValueOrDefault(id);
                var rejected = _diagnostics.Rejected.GetValueOrDefault(id);
                var name = id switch
                {
                    0 => "Motion",
                    1 => "Session",
                    2 => "LapData",
                    4 => "Participants",
                    5 => "CarSetups",
                    6 => "CarTelemetry",
                    7 => "CarStatus",
                    3 => "Event",
                    8 => "FinalClassification",
                    10 => "CarDamage",
                    12 => "TyreSets",
                    _ => "History"
                };
                builder.Append(CultureInfo.InvariantCulture, $" {name} {received}");
                if (rejected > 0)
                    builder.Append(CultureInfo.InvariantCulture, $" (rechazados {rejected})");
                if (_diagnostics.LastSize.TryGetValue(id, out var size))
                    builder.Append(CultureInfo.InvariantCulture, $" {size}B");
                if (_diagnostics.LastAt.TryGetValue(id, out var at))
                {
                    var age = now - at;
                    builder.Append(age.TotalSeconds < 2
                        ? " ahora"
                        : string.Create(CultureInfo.InvariantCulture, $" hace {age.TotalSeconds:0}s"));
                }
                else
                {
                    builder.Append(" nunca");
                }

                builder.Append(';');
            }

            builder.Append(CultureInfo.InvariantCulture,
                $" deltas con valor {_diagnostics.DeltaValues}, centinela {_diagnostics.DeltaSentinels}");
            if (_diagnostics.LastRejection is not null)
                builder.Append(CultureInfo.InvariantCulture, $" · último rechazo: {_diagnostics.LastRejection}");
            return builder.ToString();
        }
    }

    // Fallback lap-history detection between Session History cycles: when
    // the player's completed-lap count advances by exactly one and the
    // history list is aligned with it, the new last lap is appended. If we
    // joined mid-session the list is not aligned and nothing is appended;
    // the next Session History packet for the player fills it authoritatively.
    private void TrackPlayerLapCompletion(F1LapDataPacket lapData)
    {
        var playerIndex = lapData.Header.PlayerCarIndex;
        if (_playerHistoryIndex is byte knownIndex && knownIndex != playerIndex)
        {
            _playerLapHistory.Clear();
            _lastPlayerCompletedLaps = null;
        }

        _playerHistoryIndex = playerIndex;
        if (playerIndex >= lapData.Cars.Count)
            return;
        var player = lapData.Cars[playerIndex];
        var completed = player.CurrentLapNumber > 0 ? player.CurrentLapNumber - 1 : 0;
        if (_lastPlayerCompletedLaps is int previous)
        {
            if (completed == previous + 1 &&
                _playerLapHistory.Count == previous &&
                player.LastLapTimeMilliseconds is > 0 and < uint.MaxValue)
            {
                _playerLapHistory.Add(TimeSpan.FromMilliseconds(player.LastLapTimeMilliseconds));
            }
            else if (completed < previous && _playerLapHistory.Count > completed)
            {
                // Flashback/restart within the same Session UID.
                _playerLapHistory.RemoveRange(completed, _playerLapHistory.Count - completed);
            }
        }

        _lastPlayerCompletedLaps = completed;
    }

    private void EnsureSession(F1PacketHeader header)
    {
        if (_activeSessionUid == header.SessionUid && _activeFormat == header.PacketFormat)
            return;

        _activeSessionUid = header.SessionUid;
        _activeFormat = header.PacketFormat;
        _session = null;
        _participants = null;
        _lapData = null;
        _motion = null;
        _motionReceived = default;
        _fastestLap = null;
        _lapDataReceived = default;
        _bestLapMillisecondsByCar.Clear();
        _carTelemetry = null;
        _carTelemetryReceived = default;
        _carStatus = null;
        _carStatusReceived = default;
        _carSetups = null;
        _carDamage = null;
        _carDamageReceived = default;
        _historyByCar.Clear();
        _events.Clear();
        _finalClassification = null;
        _playerTyreSets = null;
        _playerLapHistory.Clear();
        _playerHistoryIndex = null;
        _lastPlayerCompletedLaps = null;
        _snapshotStore.Clear(SimulatorId);
    }

    private void TryPublishSnapshot(DateTimeOffset now)
    {
        var session = _session;
        var participants = _participants;
        var lapData = _lapData;
        if (session is null || participants is null || lapData is null)
            return;

        // Session metadata and the participant roster are cached for the active Session UID.
        // They are refreshed whenever their packets arrive, but are not aged out: EA does not
        // guarantee that these packets are emitted as frequently as Lap Data. Only Lap Data
        // must be recent before publishing a new live snapshot.
        if (now - _lapDataReceived > _maximumAge)
            return;

        var fastestLap = _fastestLap is not null && now - _fastestLapReceived <= _maximumAge ? _fastestLap : null;
        // Motion positions are only used while fresh; a frozen XY must not be
        // presented as the car's current place on the map.
        var motion = _motion is not null && now - _motionReceived <= _maximumAge ? _motion : null;
        // Same freshness rule for the player's live telemetry: a frozen
        // speed/gear must not be presented as current. Publishing is
        // triggered by every packet, so at the game's send rate the player
        // panel refreshes with Car Telemetry itself and never waits for the
        // slow Session/Participants packets (cached per Session UID above).
        var carTelemetry = _carTelemetry is not null && now - _carTelemetryReceived <= _maximumAge
            ? _carTelemetry : null;
        var carStatus = _carStatus is not null && now - _carStatusReceived <= _maximumAge
            ? _carStatus : null;
        // Wear changes slowly; a few seconds of age is still truthful.
        var carDamage = _carDamage is not null &&
                        now - _carDamageReceived <= TimeSpan.FromSeconds(5)
            ? _carDamage : null;
        if (!F1SnapshotMapper.TryCreateSnapshot(session, participants, lapData, fastestLap, motion,
                _bestLapMillisecondsByCar, carTelemetry, carStatus, _historyByCar,
                _playerLapHistory.ToArray(), _carSetups, carDamage, now, out var snapshot) ||
            snapshot is null)
            return;

        snapshot = snapshot with
        {
            Events = _events.ToArray(),
            FinalClassification = _finalClassification is null
                ? null
                : F1SnapshotMapper.ToFinalClassification(_finalClassification),
            PlayerTyreSets = _playerTyreSets is null
                ? Array.Empty<TyreSetSummary>()
                : F1SnapshotMapper.ToTyreSets(_playerTyreSets)
        };
        var result = _snapshotStore.Publish(snapshot, now, _maximumAge);
        if (result.Status != SnapshotPublishStatus.Accepted &&
            result.Status != SnapshotPublishStatus.OutOfOrder)
            Interlocked.Increment(ref _packetsRejected);
    }
}
