using System;
using System.Net;
using System.Net.Sockets;
using System.Threading;
using System.Threading.Tasks;
using TReS.Domain;
using TReS.Telemetry;

namespace TReS.Adapters.LMU;

/// <summary>
/// Receives LMU-Socket UDP scoring datagrams. The plugin is external and must be installed/configured separately.
/// Default LMU-Socket destination is 127.0.0.1:5000.
/// </summary>
public sealed class LmuUdpTelemetryAdapter : ITelemetryAdapter
{
    private readonly int _port;
    private readonly IPAddress _bindAddress;
    private readonly TimeSpan _maximumAge;
    private readonly LatestSnapshotStore _snapshotStore = new();
    private readonly LmuScoringChunkAssembler _assembler = new();
    private UdpClient? _udp;
    private CancellationTokenSource? _lifetime;
    private Task? _receiveTask;
    private LmuSessionInfo? _session;
    private int _packetsReceived;
    private int _packetsRejected;
    private string? _lastError;
    private long _lastPacketAtTicks;

    public LmuUdpTelemetryAdapter(
        int port = 5000,
        IPAddress? bindAddress = null,
        TimeSpan? maximumAge = null)
    {
        if (port is < 1 or > 65535)
            throw new ArgumentOutOfRangeException(nameof(port));

        _port = port;
        _bindAddress = bindAddress ?? IPAddress.Any;
        _maximumAge = maximumAge ?? TimeSpan.FromSeconds(2);
        if (_maximumAge <= TimeSpan.Zero)
            throw new ArgumentOutOfRangeException(nameof(maximumAge));
    }

    public string SimulatorId => "lmu";
    public string DisplayName => "Le Mans Ultimate";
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
            var udp = new UdpClient(new IPEndPoint(_bindAddress, _port));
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
                ProcessDatagram(datagram.Buffer);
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

    private void ProcessDatagram(byte[] payload)
    {
        if (!LmuJsonPacketParser.TryGetPacketType(payload, out var packetType))
        {
            Interlocked.Increment(ref _packetsRejected);
            return;
        }

        if (packetType == "ScoringInfoV01")
        {
            if (!LmuJsonPacketParser.TryParseSessionInfo(payload, out var session) || session is null)
            {
                Interlocked.Increment(ref _packetsRejected);
                return;
            }

            if (_session is not null &&
                (!string.Equals(_session.TrackName, session.TrackName, StringComparison.OrdinalIgnoreCase) ||
                 _session.Session != session.Session ||
                 session.CurrentElapsedSeconds + 1 < _session.CurrentElapsedSeconds))
            {
                _assembler.Reset();
                _snapshotStore.Clear(SimulatorId);
            }

            _session = session;
            _assembler.SetExpectedVehicleCount(session.VehicleCount);
            return;
        }

        if (packetType != "ScoringVehicles")
            return; // TelemInfoV01 and System datagrams are intentionally ignored by the standings adapter.

        if (_session is null ||
            !LmuJsonPacketParser.TryParseScoringChunk(payload, out var chunk) ||
            chunk is null)
        {
            Interlocked.Increment(ref _packetsRejected);
            return;
        }

        var assembly = _assembler.Accept(chunk);
        if (!assembly.IsComplete ||
            !LmuSnapshotMapper.TryCreateSnapshot(_session, assembly, DateTimeOffset.UtcNow, out var snapshot) ||
            snapshot is null)
            return;

        var result = _snapshotStore.Publish(snapshot, DateTimeOffset.UtcNow, _maximumAge);
        if (result.Status != SnapshotPublishStatus.Accepted)
            Interlocked.Increment(ref _packetsRejected);
    }
}
