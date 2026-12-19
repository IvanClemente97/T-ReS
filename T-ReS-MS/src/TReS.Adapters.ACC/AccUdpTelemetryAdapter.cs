using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Net.Sockets;
using System.Threading;
using System.Threading.Tasks;
using TReS.Domain;
using TReS.Telemetry;

namespace TReS.Adapters.ACC;

/// <summary>ACC Broadcasting API v2 UDP client. Configure the listener port/password in broadcasting.json.</summary>
public sealed class AccUdpTelemetryAdapter : ITelemetryAdapter
{
    private readonly string _host;
    private readonly int _port;
    private readonly string _displayName;
    private readonly string _connectionPassword;
    private readonly string _commandPassword;
    private readonly int _realtimeIntervalMilliseconds;
    private readonly TimeSpan _maximumAge;
    private readonly LatestSnapshotStore _snapshotStore = new();
    private readonly Dictionary<ushort, AccEntryListCar> _entries = new();
    private readonly Dictionary<ushort, AccCarSample> _samples = new();
    private UdpClient? _udp;
    private CancellationTokenSource? _lifetime;
    private Task? _receiveTask;
    private AccRealtimeUpdate? _session;
    private AccTrackData? _track;
    private int _connectionId;
    private bool _registered;
    private int _expectedCarCount;
    private DateTimeOffset _lastEntryListRequest = DateTimeOffset.MinValue;
    private int _packetsReceived;
    private int _packetsRejected;
    private string? _lastError;
    private long _lastPacketAtTicks;

    public AccUdpTelemetryAdapter(
        string host = "127.0.0.1",
        int port = 9000,
        string displayName = "T-ReS Multi-Sim",
        string connectionPassword = "",
        string commandPassword = "",
        int realtimeIntervalMilliseconds = 100,
        TimeSpan? maximumAge = null)
    {
        if (string.IsNullOrWhiteSpace(host))
            throw new ArgumentException("ACC host is required.", nameof(host));
        if (port is < 1 or > 65535)
            throw new ArgumentOutOfRangeException(nameof(port));
        if (realtimeIntervalMilliseconds < 0)
            throw new ArgumentOutOfRangeException(nameof(realtimeIntervalMilliseconds));

        _host = host;
        _port = port;
        _displayName = displayName;
        _connectionPassword = connectionPassword;
        _commandPassword = commandPassword;
        _realtimeIntervalMilliseconds = realtimeIntervalMilliseconds;
        _maximumAge = maximumAge ?? TimeSpan.FromSeconds(2);
        if (_maximumAge <= TimeSpan.Zero)
            throw new ArgumentOutOfRangeException(nameof(maximumAge));
    }

    public string SimulatorId => "acc";
    public string DisplayName => "Assetto Corsa Competizione";
    public AdapterConnectionState State { get; private set; } = AdapterConnectionState.Disconnected;
    public long PacketsReceived => Volatile.Read(ref _packetsReceived);
    public long PacketsRejected => Volatile.Read(ref _packetsRejected);
    public string? LastError => Volatile.Read(ref _lastError);
    public DateTimeOffset? LastPacketAt => ReadTimestamp(ref _lastPacketAtTicks);

    public async Task StartAsync(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (_udp is not null)
            return;

        State = AdapterConnectionState.Connecting;
        try
        {
            var udp = new UdpClient();
            udp.Connect(_host, _port);
            var lifetime = new CancellationTokenSource();
            _udp = udp;
            _lifetime = lifetime;
            _receiveTask = ReceiveLoopAsync(udp, lifetime.Token);
            var registration = AccBroadcastingPacketWriter.CreateRegister(
                _displayName, _connectionPassword, _realtimeIntervalMilliseconds, _commandPassword);
            await udp.SendAsync(registration, registration.Length).ConfigureAwait(false);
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
        var udp = _udp;
        if (udp is not null && _registered)
        {
            var unregister = new byte[5];
            unregister[0] = 9;
            BinaryPrimitives.WriteInt32LittleEndian(unregister.AsSpan(1), _connectionId);
            try
            {
                await udp.SendAsync(unregister, unregister.Length).ConfigureAwait(false);
            }
            catch (SocketException)
            {
            }
        }

        var lifetime = Interlocked.Exchange(ref _lifetime, null);
        udp = Interlocked.Exchange(ref _udp, null);
        lifetime?.Cancel();
        udp?.Close();

        var receiveTask = Interlocked.Exchange(ref _receiveTask, null);
        if (receiveTask is not null)
            await receiveTask.WaitAsync(cancellationToken).ConfigureAwait(false);

        lifetime?.Dispose();
        _registered = false;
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
                await HandlePacketAsync(datagram.Buffer).ConfigureAwait(false);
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

    private async Task HandlePacketAsync(byte[] payload)
    {
        if (!AccBroadcastingPacketParser.TryParse(payload, out var packet) || packet is null)
        {
            Interlocked.Increment(ref _packetsRejected);
            return;
        }

        switch (packet)
        {
            case AccRegistrationResult registration:
                _connectionId = registration.ConnectionId;
                _registered = registration.ConnectionSuccess;
                if (!registration.ConnectionSuccess)
                {
                    Volatile.Write(ref _lastError, registration.Error);
                    State = AdapterConnectionState.Faulted;
                    return;
                }

                State = AdapterConnectionState.Connected;
                await SendAsync(AccBroadcastingPacketWriter.CreateRequestEntryList(_connectionId)).ConfigureAwait(false);
                await SendAsync(AccBroadcastingPacketWriter.CreateRequestTrackData(_connectionId)).ConfigureAwait(false);
                break;

            case AccEntryList entryList:
                _expectedCarCount = entryList.CarIndexes.Count;
                _entries.Clear();
                _samples.Clear();
                _snapshotStore.Clear(SimulatorId);
                foreach (var carIndex in entryList.CarIndexes)
                    _entries[carIndex] = new AccEntryListCar(carIndex, 0, "", 0, "", "", 255, Array.Empty<AccDriverInfo>());
                break;

            case AccEntryListCar entry:
                _entries[entry.CarIndex] = entry;
                TryPublishSnapshot();
                break;

            case AccTrackData track:
                _track = track;
                break;

            case AccRealtimeUpdate session:
                if (_session is not null &&
                    (_session.EventIndex != session.EventIndex || _session.SessionIndex != session.SessionIndex))
                {
                    _samples.Clear();
                    _snapshotStore.Clear(SimulatorId);
                }
                _session = session;
                TryPublishSnapshot();
                break;

            case AccRealtimeCarUpdate carUpdate:
                if (_expectedCarCount > 0 && !_entries.ContainsKey(carUpdate.CarIndex))
                {
                    var now = DateTimeOffset.UtcNow;
                    if (now - _lastEntryListRequest > TimeSpan.FromSeconds(1) && _registered)
                    {
                        _lastEntryListRequest = now;
                        await SendAsync(AccBroadcastingPacketWriter.CreateRequestEntryList(_connectionId)).ConfigureAwait(false);
                    }
                    break;
                }

                _samples[carUpdate.CarIndex] = new AccCarSample(carUpdate, DateTimeOffset.UtcNow);
                TryPublishSnapshot();
                break;
        }
    }

    private async Task SendAsync(byte[] payload)
    {
        var udp = _udp;
        if (udp is not null)
            await udp.SendAsync(payload, payload.Length).ConfigureAwait(false);
    }

    private void TryPublishSnapshot()
    {
        var session = _session;
        if (session is null || _expectedCarCount <= 0 ||
            _entries.Count < _expectedCarCount || _samples.Count < _expectedCarCount)
            return;

        foreach (var entry in _entries.Values)
        {
            if (entry.CupCategory == byte.MaxValue)
                return; // Entry-list indexes arrived, but detailed car metadata is not ready yet.
        }

        var now = DateTimeOffset.UtcNow;
        if (!AccSnapshotMapper.TryCreateSnapshot(_track, session, _entries, _samples,
                now, _maximumAge, out var snapshot) || snapshot is null)
            return;

        var result = _snapshotStore.Publish(snapshot, now, _maximumAge);
        if (result.Status != SnapshotPublishStatus.Accepted &&
            result.Status != SnapshotPublishStatus.OutOfOrder)
            Interlocked.Increment(ref _packetsRejected);
    }
}
