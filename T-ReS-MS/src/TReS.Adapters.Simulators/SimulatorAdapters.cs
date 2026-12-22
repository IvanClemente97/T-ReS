using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Threading;
using System.Threading.Tasks;
using TReS.Adapters.AC1;
using TReS.Adapters.ACC;
using TReS.Adapters.LMU;
using TReS.Domain;
using TReS.Telemetry;

namespace TReS.Adapters.Simulators;

/// <summary>Base for poll-based shared-memory adapters: stale pages are never served as live.</summary>
public abstract class SharedMemoryAdapterBase : ITelemetryAdapter
{
    private long _samplesRead;
    private long _samplesRejected;
    private long _lastSampleTicks;
    private int _lastPacketId = int.MinValue;
    private DateTimeOffset _lastPacketChange = DateTimeOffset.MinValue;

    public abstract string SimulatorId { get; }
    public abstract string DisplayName { get; }
    public AdapterConnectionState State { get; protected set; } = AdapterConnectionState.Disconnected;
    public string? LastError { get; protected set; }
    public virtual string? DetailDiagnostics => LastError;
    public long SamplesRead => Interlocked.Read(ref _samplesRead);
    public long SamplesRejected => Interlocked.Read(ref _samplesRejected);
    public DateTimeOffset? LastSampleAt =>
        Interlocked.Read(ref _lastSampleTicks) is long ticks && ticks != 0
            ? new DateTimeOffset(ticks, TimeSpan.Zero) : null;

    public virtual Task StartAsync(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        State = AdapterConnectionState.Connecting;
        return Task.CompletedTask;
    }

    public abstract ValueTask<SessionSnapshot?> ReadLatestAsync(CancellationToken cancellationToken);

    public virtual Task StopAsync(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        State = AdapterConnectionState.Disconnected;
        return Task.CompletedTask;
    }

    public virtual ValueTask DisposeAsync()
    {
        State = AdapterConnectionState.Disconnected;
        return ValueTask.CompletedTask;
    }

    protected SessionSnapshot? Accept(SessionSnapshot? snapshot, DateTimeOffset now)
    {
        if (snapshot is null)
        {
            Interlocked.Increment(ref _samplesRejected);
            if (State != AdapterConnectionState.Faulted)
                State = AdapterConnectionState.Connecting;
            return null;
        }
        LastError = null;
        State = AdapterConnectionState.Connected;
        Interlocked.Increment(ref _samplesRead);
        Interlocked.Exchange(ref _lastSampleTicks, now.UtcDateTime.Ticks);
        return snapshot;
    }

    protected SessionSnapshot? Waiting(string detail)
    {
        LastError = detail;
        State = AdapterConnectionState.Connecting;
        return null;
    }

    /// <summary>True when packetId has not advanced for over 2 s (menu/pause/exit frozen page).</summary>
    protected bool IsStalePacket(int packetId, DateTimeOffset now)
    {
        if (packetId != _lastPacketId)
        {
            _lastPacketId = packetId;
            _lastPacketChange = now;
            return false;
        }
        return now - _lastPacketChange > TimeSpan.FromSeconds(2);
    }
}

/// <summary>LMU native LMU_Data first; LMU-Socket UDP only as documented legacy fallback.</summary>
public sealed class LmuTelemetryAdapter : SharedMemoryAdapterBase
{
    private readonly SharedMemoryPage _page = new("LMU_Data", IsiSnapshotMapper.LmuObjectSize);
    private readonly LmuUdpTelemetryAdapter _legacy;
    private string _source = "sin fuente";

    public LmuTelemetryAdapter(int legacyPort = 5000) => _legacy = new LmuUdpTelemetryAdapter(legacyPort);

    public override string SimulatorId => "lmu";
    public override string DisplayName => "Le Mans Ultimate";
    public override string? DetailDiagnostics =>
        $"LMU fuente: {_source}. Nativo LMU_Data (Enable Plugins ON) preferido; " +
        $"LMU-Socket UDP heredado: {_legacy.Diagnosis}";

    public override async Task StartAsync(CancellationToken cancellationToken)
    {
        await base.StartAsync(cancellationToken).ConfigureAwait(false);
        try { await _legacy.StartAsync(cancellationToken).ConfigureAwait(false); }
        catch (Exception ex) when (ex is SocketException or ArgumentException)
        {
            // Legacy port busy must not block the native path.
            LastError = $"LMU-Socket heredado no disponible: {ex.Message}";
        }
    }

    public override async ValueTask<SessionSnapshot?> ReadLatestAsync(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var now = DateTimeOffset.UtcNow;
        if (_page.TryRead(out var bytes) &&
            IsiSnapshotMapper.TryCreateLmuNative(bytes, now, out var native) && native is not null)
        {
            _source = "nativa LMU_Data";
            return Accept(native, now);
        }
        var legacy = await _legacy.ReadLatestAsync(cancellationToken).ConfigureAwait(false);
        if (legacy is not null)
        {
            _source = "heredada LMU-Socket UDP";
            return Accept(legacy, now);
        }
        _source = "sin fuente";
        return Waiting(
            "Esperando a LMU: activa Settings → Gameplay → Enable Plugins ON y reinicia LMU " +
            $"(memoria nativa LMU_Data: {_page.LastError ?? "sin sesión"}). " +
            "Alternativa heredada LMU-Socket UDP 5000 según docs/lmu-plugin-setup.md.");
    }

    public override async Task StopAsync(CancellationToken cancellationToken)
    {
        _page.Close();
        await _legacy.StopAsync(cancellationToken).ConfigureAwait(false);
        await base.StopAsync(cancellationToken).ConfigureAwait(false);
    }

    public override async ValueTask DisposeAsync()
    {
        _page.Dispose();
        await _legacy.DisposeAsync().ConfigureAwait(false);
        await base.DisposeAsync().ConfigureAwait(false);
    }
}

/// <summary>rFactor 2 via The Iron Wolf Shared Memory Map plugin buffers (read-only).</summary>
public sealed class Rf2TelemetryAdapter : SharedMemoryAdapterBase
{
    private readonly SharedMemoryPage _scoring = new("$rFactor2SMMP_Scoring$", IsiSnapshotMapper.Rf2ScoringSize);
    private readonly SharedMemoryPage _telemetry = new("$rFactor2SMMP_Telemetry$", IsiSnapshotMapper.Rf2TelemetrySize);

    public override string SimulatorId => "rf2";
    public override string DisplayName => "rFactor 2";
    public override string? DetailDiagnostics =>
        "rF2: plugin rFactor2SharedMemoryMapPlugin64.dll en Bin64\\Plugins, habilitado en " +
        "Settings → Plugins; buffers Scoring+Telemetry de solo lectura. " + (LastError ?? "OK");

    public override ValueTask<SessionSnapshot?> ReadLatestAsync(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var now = DateTimeOffset.UtcNow;
        if (!_scoring.TryRead(out var scoring))
            return ValueTask.FromResult(Waiting(
                "Esperando a rFactor 2: instala rFactor2SharedMemoryMapPlugin64.dll en " +
                $"rFactor 2\\Bin64\\Plugins, habilítalo y entra en pista ({_scoring.LastError})."));
        _telemetry.TryRead(out var telemetry);
        if (IsiSnapshotMapper.TryCreateRf2(scoring, telemetry, now, out var snapshot) && snapshot is not null)
            return ValueTask.FromResult(Accept(snapshot, now));
        return ValueTask.FromResult(Waiting(
            "rF2: buffers presentes pero sin sesión válida o lectura rasgada; entra en pista y " +
            "comprueba que el plugin está habilitado (clave \" Enabled\": 1 en CustomPluginVariables.JSON)."));
    }

    public override Task StopAsync(CancellationToken cancellationToken)
    {
        _scoring.Close();
        _telemetry.Close();
        return base.StopAsync(cancellationToken);
    }

    public override ValueTask DisposeAsync()
    {
        _scoring.Dispose();
        _telemetry.Dispose();
        return base.DisposeAsync();
    }
}

/// <summary>Automobilista 2 via $pcars2$ shared memory (Project CARS 2 format).</summary>
public sealed class Ams2TelemetryAdapter : SharedMemoryAdapterBase
{
    private readonly SharedMemoryPage _page = new("$pcars2$", Ams2SnapshotMapper.SharedMemorySize);
    private int _lastSequence = int.MinValue;
    private DateTimeOffset _lastSequenceChange = DateTimeOffset.MinValue;

    public override string SimulatorId => "ams2";
    public override string DisplayName => "Automobilista 2";
    public override string? DetailDiagnostics =>
        "AMS2: Options → System → Use Shared Memory = Project CARS 2, Save y reinicia. " +
        (LastError ?? "OK");

    public override ValueTask<SessionSnapshot?> ReadLatestAsync(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var now = DateTimeOffset.UtcNow;
        if (!_page.TryRead(out var bytes))
            return ValueTask.FromResult(Waiting(
                "Esperando a AMS2: Options → System → Use Shared Memory = Project CARS 2, " +
                $"Save, reinicia AMS2 y entra en sesión ({_page.LastError})."));
        var version = Bin.U32(bytes, 0);
        if (version != Ams2SnapshotMapper.SupportedVersion)
            return ValueTask.FromResult(Waiting(
                $"AMS2: versión de memoria compartida {version} no soportada " +
                $"(esperada {Ams2SnapshotMapper.SupportedVersion}); no se interpreta un layout desconocido."));
        var sequence = Bin.I32(bytes, 7320);
        if (sequence != _lastSequence)
        {
            _lastSequence = sequence;
            _lastSequenceChange = now;
        }
        else if (now - _lastSequenceChange > TimeSpan.FromSeconds(2) && Bin.U32(bytes, 8) != 2)
        {
            return ValueTask.FromResult(Waiting("AMS2: datos congelados (menú/pausa); no se sirven como en vivo."));
        }
        if (Ams2SnapshotMapper.TryCreateSnapshot(bytes, now, out var snapshot) && snapshot is not null)
            return ValueTask.FromResult(Accept(snapshot, now));
        return ValueTask.FromResult(Waiting("AMS2: memoria presente pero sin sesión/participantes válidos; entra en pista."));
    }

    public override Task StopAsync(CancellationToken cancellationToken)
    {
        _page.Close();
        return base.StopAsync(cancellationToken);
    }

    public override ValueTask DisposeAsync()
    {
        _page.Dispose();
        return base.DisposeAsync();
    }
}

/// <summary>Reads acpmf_* pages for one expected Kunos game. Never creates the mapping.</summary>
internal sealed class AcSharedMemoryReader : IDisposable
{
    private readonly SharedMemoryPage _physics = new(@"Local\acpmf_physics", AcSharedMemoryMapper.PhysicsSize);
    private readonly SharedMemoryPage _graphics;
    private readonly SharedMemoryPage _static = new(@"Local\acpmf_static", AcSharedMemoryMapper.StaticSize);
    private readonly bool _isAcc;
    private readonly string _simulatorId;

    public AcSharedMemoryReader(bool isAcc, string simulatorId)
    {
        _isAcc = isAcc;
        _simulatorId = simulatorId;
        _graphics = new SharedMemoryPage(@"Local\acpmf_graphics",
            isAcc ? AcSharedMemoryMapper.AccGraphicsSize : 1024);
    }

    public string? LastError { get; private set; }

    public bool TryRead(DateTimeOffset now, out AcPlayerData? data)
    {
        data = null;
        if (!_physics.TryRead(out var physics) || !_graphics.TryRead(out var graphics) ||
            !_static.TryRead(out var staticPage))
        {
            LastError = _physics.LastError ?? _graphics.LastError ?? _static.LastError;
            return false;
        }
        if (!AcSharedMemoryMapper.TryParsePlayer(physics, graphics, staticPage, _isAcc, _simulatorId, now, out data))
        {
            LastError = "páginas acpmf_* presentes pero sin sesión válida o layout no reconocido";
            return false;
        }
        LastError = null;
        return true;
    }

    public void Dispose()
    {
        _physics.Dispose();
        _graphics.Dispose();
        _static.Dispose();
    }
}

/// <summary>
/// ACC composite: Broadcasting UDP is the grid truth (names/positions/times);
/// shared memory enriches only the player car (pedals/fuel/pressures/gaps)
/// and provides a player-only fallback if Broadcasting is not configured.
/// </summary>
public sealed class AccTelemetryAdapter : SharedMemoryAdapterBase
{
    private readonly AccUdpTelemetryAdapter _broadcasting;
    private readonly AcSharedMemoryReader _memory = new(isAcc: true, "acc");
    private string _source = "sin fuente";

    public AccTelemetryAdapter(string host, int port, string displayName,
        string connectionPassword, string commandPassword, int realtimeIntervalMilliseconds)
    {
        _broadcasting = new AccUdpTelemetryAdapter(host, port, displayName,
            connectionPassword, commandPassword, realtimeIntervalMilliseconds);
    }

    public override string SimulatorId => "acc";
    public override string DisplayName => "Assetto Corsa Competizione";
    public override string? DetailDiagnostics =>
        $"ACC fuente: {_source}. Broadcasting UDP para parrilla; memoria acpmf_* para tu coche. " +
        (_broadcasting.LastError ?? _memory.LastError ?? "OK");

    public override async Task StartAsync(CancellationToken cancellationToken)
    {
        await base.StartAsync(cancellationToken).ConfigureAwait(false);
        await _broadcasting.StartAsync(cancellationToken).ConfigureAwait(false);
    }

    public override async ValueTask<SessionSnapshot?> ReadLatestAsync(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var now = DateTimeOffset.UtcNow;
        var grid = await _broadcasting.ReadLatestAsync(cancellationToken).ConfigureAwait(false);
        _memory.TryRead(now, out var playerData);
        if (grid is not null)
        {
            _source = playerData is null ? "Broadcasting UDP" : "Broadcasting UDP + memoria compartida";
            return Accept(playerData is null ? grid : EnrichPlayer(grid, playerData), now);
        }
        if (playerData is not null && playerData.Status == 2)
        {
            _source = "solo memoria compartida (sin Broadcasting: sin nombres de rivales)";
            return Accept(PlayerOnlySnapshot("acc", playerData, now), now);
        }
        _source = "sin fuente";
        return Waiting(
            "Esperando a ACC: entra en sesión; para parrilla completa configura broadcasting.json " +
            "(updListenerPort 9000) y reinicia ACC. Memoria compartida: " +
            (_memory.LastError ?? "sin sesión") + ".");
    }

    internal static SessionSnapshot EnrichPlayer(SessionSnapshot grid, AcPlayerData data)
    {
        var cars = grid.Cars.Select(car =>
        {
            if (!car.IsPlayer) return car;
            var p = data.PlayerCar;
            return car with
            {
                SpeedKmh = p.SpeedKmh ?? car.SpeedKmh,
                Throttle = p.Throttle ?? car.Throttle,
                Brake = p.Brake ?? car.Brake,
                Gear = p.Gear ?? car.Gear,
                DrsActive = p.DrsActive ?? car.DrsActive,
                TyreCompound = car.TyreCompound ?? p.TyreCompound,
                TyrePressuresBar = p.TyrePressuresBar ?? car.TyrePressuresBar,
                FuelLiters = p.FuelLiters ?? car.FuelLiters,
                FuelRemainingLaps = p.FuelRemainingLaps ?? car.FuelRemainingLaps,
                FrontBrakeBiasPercent = p.FrontBrakeBiasPercent ?? car.FrontBrakeBiasPercent,
                Steering = p.Steering ?? car.Steering,
                GForceLateral = p.GForceLateral ?? car.GForceLateral,
                GForceLongitudinal = p.GForceLongitudinal ?? car.GForceLongitudinal,
                GForceVertical = p.GForceVertical ?? car.GForceVertical,
                TyreSurfaceTempsC = p.TyreSurfaceTempsC ?? car.TyreSurfaceTempsC,
                TyreInnerTempsC = p.TyreInnerTempsC ?? car.TyreInnerTempsC,
                BrakeTempsC = p.BrakeTempsC ?? car.BrakeTempsC,
                InPits = p.InPits ?? car.InPits,
                LapProgress = car.LapProgress ?? p.LapProgress
            };
        }).ToArray();
        return grid with { Cars = cars };
    }

    internal static SessionSnapshot PlayerOnlySnapshot(string simulatorId, AcPlayerData data, DateTimeOffset now) =>
        new(simulatorId, data.Track, data.Layout, now, new[] { data.PlayerCar })
        {
            TrackId = data.Track is null ? null : data.Layout is null ? data.Track : $"{data.Track}:{data.Layout}",
            SessionId = $"{simulatorId}-memory:{data.Track}:{data.Session}",
            Phase = AcSharedMemoryMapper.PhaseFromSession(data.Session),
            TrackLengthMeters = Bin.Finite(data.TrackLengthMeters, 1, 100000),
            SessionTimeRemaining = Bin.Finite(data.SessionTimeLeftSeconds, 0, 86400) is double left
                ? TimeSpan.FromSeconds(left) : null,
            AirTemperatureC = data.AirTempC != 0 ? data.AirTempC : null,
            TrackTemperatureC = data.RoadTempC != 0 ? data.RoadTempC : null
        };

    public override async Task StopAsync(CancellationToken cancellationToken)
    {
        await _broadcasting.StopAsync(cancellationToken).ConfigureAwait(false);
        await base.StopAsync(cancellationToken).ConfigureAwait(false);
    }

    public override async ValueTask DisposeAsync()
    {
        _memory.Dispose();
        await _broadcasting.DisposeAsync().ConfigureAwait(false);
        await base.DisposeAsync().ConfigureAwait(false);
    }
}

/// <summary>
/// AC1 composite: native shared memory for the player car, CSP Lua UDP for
/// the full grid when installed, legacy JSON bridge as fallback. Without CSP
/// or bridge only the player is shown and diagnostics say so; rival positions
/// are never invented.
/// </summary>
public sealed class Ac1TelemetryAdapter : SharedMemoryAdapterBase
{
    private readonly AcSharedMemoryReader _memory = new(isAcc: false, "assetto_corsa_2014");
    private readonly Ac1JsonTelemetryAdapter? _json;
    private readonly int _cspPort;
    private UdpClient? _udp;
    private CancellationTokenSource? _lifetime;
    private Task? _receiveTask;
    private SessionSnapshot? _cspSnapshot;
    private long _cspPackets;
    private long _cspRejected;
    private string _source = "sin fuente";

    public Ac1TelemetryAdapter(string? jsonSnapshotPath, int cspPort = 20778)
    {
        _json = string.IsNullOrWhiteSpace(jsonSnapshotPath) ? null : new Ac1JsonTelemetryAdapter(jsonSnapshotPath);
        _cspPort = cspPort is >= 1 and <= 65535 ? cspPort : 20778;
    }

    public override string SimulatorId => "assetto_corsa_2014";
    public override string DisplayName => "Assetto Corsa (2014) + CSP";
    public override string? DetailDiagnostics =>
        $"AC1 fuente: {_source}. Memoria nativa = tu coche; CSP Lua UDP {_cspPort} = parrilla " +
        $"(paquetes {_cspPackets}, rechazados {_cspRejected}); puente JSON heredado opcional. " +
        (_memory.LastError ?? "OK");

    public override async Task StartAsync(CancellationToken cancellationToken)
    {
        await base.StartAsync(cancellationToken).ConfigureAwait(false);
        if (_json is not null) await _json.StartAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            _udp = new UdpClient(new IPEndPoint(IPAddress.Loopback, _cspPort));
            _lifetime = new CancellationTokenSource();
            _receiveTask = ReceiveLoopAsync(_udp, _lifetime.Token);
        }
        catch (Exception ex) when (ex is SocketException or ArgumentException)
        {
            LastError = $"CSP UDP {_cspPort} no disponible: {ex.Message}";
        }
    }

    private async Task ReceiveLoopAsync(UdpClient udp, CancellationToken cancellationToken)
    {
        try
        {
            while (!cancellationToken.IsCancellationRequested)
            {
                var datagram = await udp.ReceiveAsync(cancellationToken).ConfigureAwait(false);
                Interlocked.Increment(ref _cspPackets);
                if (CspSnapshotParser.TryParse(datagram.Buffer, DateTimeOffset.UtcNow, out var snapshot) &&
                    snapshot is not null)
                    Volatile.Write(ref _cspSnapshot, snapshot);
                else
                    Interlocked.Increment(ref _cspRejected);
            }
        }
        catch (Exception ex) when (ex is OperationCanceledException or ObjectDisposedException or SocketException)
        {
            // Stopped or socket closed: CSP is optional, memory path continues.
        }
    }

    public override async ValueTask<SessionSnapshot?> ReadLatestAsync(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var now = DateTimeOffset.UtcNow;
        _memory.TryRead(now, out var playerData);
        var csp = Volatile.Read(ref _cspSnapshot);
        if (csp is not null && now - csp.SourceTimestamp <= TimeSpan.FromSeconds(2))
        {
            _source = playerData is null ? "CSP Lua UDP" : "CSP Lua UDP + memoria nativa";
            return Accept(playerData is null ? csp : AccTelemetryAdapter.EnrichPlayer(csp, playerData), now);
        }
        if (_json is not null)
        {
            var json = await _json.ReadLatestAsync(cancellationToken).ConfigureAwait(false);
            if (json is not null)
            {
                _source = playerData is null ? "puente JSON heredado" : "puente JSON + memoria nativa";
                return Accept(playerData is null ? json : AccTelemetryAdapter.EnrichPlayer(json, playerData), now);
            }
        }
        if (playerData is not null && playerData.Status == 2)
        {
            _source = "solo memoria nativa (sin CSP: sin rivales)";
            return Accept(AccTelemetryAdapter.PlayerOnlySnapshot(SimulatorId, playerData, now), now);
        }
        _source = "sin fuente";
        return Waiting(
            "Esperando a AC1: entra en sesión (memoria nativa, sin plugin). Para rivales instala " +
            $"la app Lua TReS-CSP (UDP {_cspPort}) según docs/simulators-research.md. " +
            (_memory.LastError ?? string.Empty));
    }

    public override async Task StopAsync(CancellationToken cancellationToken)
    {
        var lifetime = Interlocked.Exchange(ref _lifetime, null);
        var udp = Interlocked.Exchange(ref _udp, null);
        lifetime?.Cancel();
        udp?.Close();
        if (_receiveTask is not null)
        {
            try { await _receiveTask.WaitAsync(cancellationToken).ConfigureAwait(false); }
            catch (Exception ex) when (ex is OperationCanceledException or TimeoutException) { }
            _receiveTask = null;
        }
        lifetime?.Dispose();
        if (_json is not null) await _json.StopAsync(cancellationToken).ConfigureAwait(false);
        await base.StopAsync(cancellationToken).ConfigureAwait(false);
    }

    public override async ValueTask DisposeAsync()
    {
        await StopAsync(CancellationToken.None).ConfigureAwait(false);
        _memory.Dispose();
        if (_json is not null) await _json.DisposeAsync().ConfigureAwait(false);
        await base.DisposeAsync().ConfigureAwait(false);
    }
}
