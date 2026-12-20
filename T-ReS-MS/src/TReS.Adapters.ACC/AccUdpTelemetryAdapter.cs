using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Net.Sockets;
using System.Threading;
using System.Threading.Tasks;
using TReS.Domain;
using TReS.Telemetry;

namespace TReS.Adapters.ACC;

/// <summary>
/// ACC Broadcasting API v2 UDP client. Configure the listener port/password in broadcasting.json.
///
/// When ACC is not running (or Broadcasting is disabled) there is simply no
/// server on the UDP port: the registration datagram triggers an ICMP port
/// unreachable, which Windows surfaces on the connected socket as
/// WSAECONNRESET (10054, "Se ha forzado la interrupción de una conexión
/// existente por el host remoto") on the next receive/send. That is the
/// normal "game not open yet" situation, not a fault, so the adapter stays
/// in <see cref="AdapterConnectionState.Connecting"/> (painted by the UI as
/// "Buscando simulador") with a Spanish waiting detail and calmly retries
/// the registration with backoff until ACC appears. Only genuinely broken
/// setups (unresolvable host, local socket errors, an explicit registration
/// rejection from ACC) become <see cref="AdapterConnectionState.Faulted"/>.
/// </summary>
public sealed class AccUdpTelemetryAdapter : ITelemetryAdapter
{
    // SIO_UDP_CONNRESET (0x9800000C): on Windows, disabling it stops the
    // socket from reporting ICMP port unreachable as WSAECONNRESET on
    // receive, so waiting for ACC is silent instead of an exception. The
    // classification in IsServerUnavailableError covers the platforms and
    // cases where the error still surfaces (e.g. Linux ECONNREFUSED).
    private const int SioUdpConnReset = -1744830452;
    private static readonly TimeSpan InitialRegistrationRetryDelay = TimeSpan.FromSeconds(1);
    private static readonly TimeSpan MaximumRegistrationRetryDelay = TimeSpan.FromSeconds(5);
    private static readonly TimeSpan ReceiveErrorPause = TimeSpan.FromMilliseconds(500);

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
    private Task? _registrationTask;
    private AccRealtimeUpdate? _session;
    private AccTrackData? _track;
    private int _connectionId;
    private volatile bool _registered;
    // Set when ACC explicitly rejects the registration (e.g. wrong
    // password): that is a configuration fault, so the retry loop must not
    // keep re-registering against a server that already said no. The
    // receive loop stays alive, so a later successful registration result
    // still recovers the adapter without a restart.
    private int _registrationRejected;
    private volatile int _state = (int)AdapterConnectionState.Disconnected;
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
    public AdapterConnectionState State
    {
        get => (AdapterConnectionState)_state;
        private set => _state = (int)value;
    }
    public long PacketsReceived => Volatile.Read(ref _packetsReceived);
    public long PacketsRejected => Volatile.Read(ref _packetsRejected);
    // While waiting for ACC this carries the Spanish waiting detail (the
    // coordinator/UI show it as the adapter status detail); it is cleared
    // once ACC accepts the registration, and only holds a real error
    // description when the adapter is Faulted.
    public string? LastError => Volatile.Read(ref _lastError);
    public DateTimeOffset? LastPacketAt => ReadTimestamp(ref _lastPacketAtTicks);

    /// <summary>
    /// True when a socket error just means "no ACC Broadcasting server is
    /// answering" (game closed, Broadcasting disabled or wrong port): the
    /// ICMP port unreachable reported as ConnectionReset on Windows
    /// (WSAECONNRESET 10054) or ConnectionRefused on Linux, plus the
    /// unreachable-host/network variants. These keep the adapter waiting
    /// and retrying instead of faulting; every other socket error is a
    /// real local/configuration problem.
    /// </summary>
    public static bool IsServerUnavailableError(SocketError socketError) => socketError is
        SocketError.ConnectionReset or
        SocketError.ConnectionRefused or
        SocketError.HostUnreachable or
        SocketError.NetworkUnreachable;

    private string WaitingDetail =>
        $"Esperando a ACC: sin conexión con el servidor Broadcasting en {_host}:{_port}; " +
        "reintentando automáticamente.";

    public async Task StartAsync(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (_udp is not null)
            return;

        // ACC may not be open yet: start out waiting, not faulted. The
        // registration retry loop keeps trying until the game appears, so
        // StartAsync must not throw just because nobody answered.
        MarkWaitingForServer();
        UdpClient? udp = null;
        CancellationTokenSource? lifetime = null;
        try
        {
            udp = new UdpClient();
            DisableUdpConnectionReset(udp);
            udp.Connect(_host, _port);
            lifetime = new CancellationTokenSource();
            _udp = udp;
            _lifetime = lifetime;
            _receiveTask = ReceiveLoopAsync(udp, lifetime.Token);
            _registrationTask = RegistrationRetryLoopAsync(lifetime.Token);
            await SendRegisterAsync().ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is SocketException or ArgumentException)
        {
            // A real setup problem (unresolvable host, local socket error):
            // tear everything down so a later StartAsync can retry cleanly,
            // and surface a Spanish detail instead of the raw OS message.
            var receiveTask = Interlocked.Exchange(ref _receiveTask, null);
            var registrationTask = Interlocked.Exchange(ref _registrationTask, null);
            Interlocked.Exchange(ref _lifetime, null);
            Interlocked.Exchange(ref _udp, null);
            lifetime?.Cancel();
            udp?.Close();
            foreach (var task in new[] { receiveTask, registrationTask })
            {
                if (task is null)
                    continue;
                try
                {
                    await task.ConfigureAwait(false);
                }
                catch
                {
                    // The loops are being torn down; their outcome is moot.
                }
            }
            lifetime?.Dispose();
            _registered = false;

            var detail = ex is SocketException socketException
                ? DescribeSocketError(socketException)
                : $"ACC: configuración de conexión no válida: {ex.Message}";
            MarkFaulted(detail);
            throw new InvalidOperationException(detail, ex);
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
                // ACC may already be gone; unregistering is best effort.
            }
            catch (ObjectDisposedException)
            {
            }
        }

        var lifetime = Interlocked.Exchange(ref _lifetime, null);
        udp = Interlocked.Exchange(ref _udp, null);
        lifetime?.Cancel();
        udp?.Close();

        var receiveTask = Interlocked.Exchange(ref _receiveTask, null);
        var registrationTask = Interlocked.Exchange(ref _registrationTask, null);
        var tasks = new List<Task>(2);
        if (receiveTask is not null)
            tasks.Add(receiveTask);
        if (registrationTask is not null)
            tasks.Add(registrationTask);
        if (tasks.Count > 0)
            await Task.WhenAll(tasks).WaitAsync(cancellationToken).ConfigureAwait(false);

        lifetime?.Dispose();
        _registered = false;
        Volatile.Write(ref _registrationRejected, 0);
        if (State == AdapterConnectionState.Connecting)
            Volatile.Write(ref _lastError, null);
        State = AdapterConnectionState.Disconnected;
    }

    public async ValueTask DisposeAsync()
    {
        await StopAsync(CancellationToken.None).ConfigureAwait(false);
    }

    private async Task ReceiveLoopAsync(UdpClient udp, CancellationToken cancellationToken)
    {
        while (!cancellationToken.IsCancellationRequested)
        {
            try
            {
                var datagram = await udp.ReceiveAsync(cancellationToken).ConfigureAwait(false);
                Interlocked.Increment(ref _packetsReceived);
                Interlocked.Exchange(ref _lastPacketAtTicks, DateTimeOffset.UtcNow.UtcDateTime.Ticks);
                await HandlePacketAsync(datagram.Buffer).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                return;
            }
            catch (ObjectDisposedException) when (cancellationToken.IsCancellationRequested)
            {
                return;
            }
            catch (SocketException) when (cancellationToken.IsCancellationRequested)
            {
                return;
            }
            catch (SocketException ex) when (IsServerUnavailableError(ex.SocketErrorCode))
            {
                // Nobody is listening on the Broadcasting port (ACC closed
                // or Broadcasting disabled): the ICMP port unreachable
                // surfaced here as ConnectionReset/ConnectionRefused. The
                // socket stays usable once the error is consumed, so keep
                // receiving and let the registration loop retry with
                // backoff; pause briefly so a socket that keeps reporting
                // the error cannot spin this loop.
                MarkWaitingForServer();
                if (!await DelayQuietlyAsync(ReceiveErrorPause, cancellationToken).ConfigureAwait(false))
                    return;
            }
            catch (SocketException ex)
            {
                MarkFaulted(DescribeSocketError(ex));
                return;
            }
            catch (Exception ex)
            {
                MarkFaulted($"ACC: error inesperado recibiendo telemetría: {ex.Message}");
                return;
            }
        }
    }

    /// <summary>
    /// Re-sends the Broadcasting registration while ACC has not answered,
    /// backing off from 1 s to a calm 5 s cap, so opening ACC after T-ReS
    /// connects on its own. It stays out of the way once registered, and
    /// does not hammer a server that explicitly rejected the registration.
    /// </summary>
    private async Task RegistrationRetryLoopAsync(CancellationToken cancellationToken)
    {
        var delay = InitialRegistrationRetryDelay;
        while (!cancellationToken.IsCancellationRequested)
        {
            if (!await DelayQuietlyAsync(delay, cancellationToken).ConfigureAwait(false))
                return;

            if (_registered ||
                Volatile.Read(ref _registrationRejected) != 0 ||
                State != AdapterConnectionState.Connecting)
            {
                delay = InitialRegistrationRetryDelay;
                continue;
            }

            try
            {
                await SendRegisterAsync().ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                return;
            }
            catch (ObjectDisposedException) when (cancellationToken.IsCancellationRequested)
            {
                return;
            }
            catch (SocketException ex)
            {
                // SendAsync already absorbed the "no server" errors; this
                // is a real local socket problem.
                MarkFaulted(DescribeSocketError(ex));
                return;
            }

            delay = TimeSpan.FromTicks(Math.Min(delay.Ticks * 2, MaximumRegistrationRetryDelay.Ticks));
        }
    }

    private void MarkWaitingForServer()
    {
        _registered = false;
        Volatile.Write(ref _registrationRejected, 0);
        Volatile.Write(ref _lastError, WaitingDetail);
        // Connecting is what the UI paints as "Buscando simulador": the
        // waiting state, as opposed to Disconnected ("Desconectado", only
        // when stopped) and Faulted ("Error").
        State = AdapterConnectionState.Connecting;
    }

    private void MarkFaulted(string detail)
    {
        Volatile.Write(ref _lastError, detail);
        State = AdapterConnectionState.Faulted;
    }

    private string DescribeSocketError(SocketException exception)
    {
        var code = $"{exception.SocketErrorCode} {(int)exception.SocketErrorCode}";
        return exception.SocketErrorCode switch
        {
            SocketError.AddressAlreadyInUse =>
                $"ACC: el puerto UDP local ya está en uso ({code}).",
            SocketError.AccessDenied =>
                $"ACC: acceso denegado al socket UDP ({code}).",
            SocketError.HostNotFound or SocketError.NoData or SocketError.TryAgain =>
                $"ACC: no se pudo resolver el host «{_host}» ({code}).",
            _ => $"ACC: error de socket UDP ({code}): {exception.Message}"
        };
    }

    private static void DisableUdpConnectionReset(UdpClient udp)
    {
        if (!OperatingSystem.IsWindows())
            return;

        try
        {
            // FALSE: do not report ICMP port unreachable as WSAECONNRESET.
            udp.Client.IOControl(SioUdpConnReset, new byte[4], null);
        }
        catch (Exception ex) when (ex is SocketException or ObjectDisposedException or PlatformNotSupportedException)
        {
            // Best effort only: IsServerUnavailableError still turns the
            // resulting ConnectionReset into the waiting state.
        }
    }

    private static async Task<bool> DelayQuietlyAsync(TimeSpan delay, CancellationToken cancellationToken)
    {
        try
        {
            await Task.Delay(delay, cancellationToken).ConfigureAwait(false);
            return true;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            return false;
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
                    // ACC answered and said no (e.g. wrong connection
                    // password): a real configuration fault, unlike the
                    // silent no-server case. Stop re-registering, but keep
                    // receiving so a later success can still recover.
                    Volatile.Write(ref _registrationRejected, 1);
                    MarkFaulted(string.IsNullOrWhiteSpace(registration.Error)
                        ? "ACC rechazó el registro Broadcasting."
                        : $"ACC rechazó el registro Broadcasting: {registration.Error}");
                    return;
                }

                Volatile.Write(ref _registrationRejected, 0);
                Volatile.Write(ref _lastError, null);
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

    private Task SendRegisterAsync()
    {
        var registration = AccBroadcastingPacketWriter.CreateRegister(
            _displayName, _connectionPassword, _realtimeIntervalMilliseconds, _commandPassword);
        return SendAsync(registration);
    }

    private async Task SendAsync(byte[] payload)
    {
        var udp = _udp;
        if (udp is null)
            return;

        try
        {
            await udp.SendAsync(payload, payload.Length).ConfigureAwait(false);
        }
        catch (SocketException ex) when (IsServerUnavailableError(ex.SocketErrorCode))
        {
            // The ICMP port unreachable can also surface on send when ACC
            // is not there: waiting, not a fault. The registration loop
            // retries with backoff.
            MarkWaitingForServer();
        }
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
