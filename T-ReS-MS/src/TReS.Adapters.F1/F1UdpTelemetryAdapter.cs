using System;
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
    private F1FastestLapEventPacket? _fastestLap;
    private DateTimeOffset _fastestLapReceived;
    private DateTimeOffset _lapDataReceived;
    private ulong? _activeSessionUid;
    private ushort? _activeFormat;
    private int _packetsReceived;
    private int _packetsRejected;
    private string? _lastError;
    private long _lastPacketAtTicks;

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
    public string DisplayName => "F1 25 / 2026 Season Pack";
    public AdapterConnectionState State { get; private set; } = AdapterConnectionState.Disconnected;
    public long PacketsReceived => Volatile.Read(ref _packetsReceived);
    public long PacketsRejected => Volatile.Read(ref _packetsRejected);
    public string? LastError => Volatile.Read(ref _lastError);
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
            return;
        }

        if (packetId is not (0 or 1 or 2 or 3 or 4))
            return;

        if (!F1UdpPacketParser.TryParse(payload, out var packet) || packet is null)
        {
            Interlocked.Increment(ref _packetsRejected);
            return;
        }

        EnsureSession(packet.Header);
        var now = DateTimeOffset.UtcNow;
        switch (packet)
        {
            case F1SessionPacket session:
                _session = session;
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
                break;
            case F1FastestLapEventPacket fastestLap when fastestLap.EventCode == "FTLP" && fastestLap.LapTimeSeconds is > 0:
                _fastestLap = fastestLap;
                _fastestLapReceived = now;
                break;
        }

        TryPublishSnapshot(now);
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
        if (!F1SnapshotMapper.TryCreateSnapshot(session, participants, lapData, fastestLap, motion, now, out var snapshot) ||
            snapshot is null)
            return;

        var result = _snapshotStore.Publish(snapshot, now, _maximumAge);
        if (result.Status != SnapshotPublishStatus.Accepted &&
            result.Status != SnapshotPublishStatus.OutOfOrder)
            Interlocked.Increment(ref _packetsRejected);
    }
}
