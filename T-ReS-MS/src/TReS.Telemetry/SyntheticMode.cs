using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using TReS.Domain;

namespace TReS.Telemetry;

/// <summary>Escenarios del modo sintético integrado (Fase 0 / EPIC-5).</summary>
public enum SyntheticScenario
{
    Race,
    Qualifying,
    Practice,
    Disconnect,
    CorruptData,
    StaleData
}

/// <summary>
/// Parámetros de una sesión sintética. La semilla hace la secuencia
/// determinista: misma semilla + mismo instante = mismo snapshot, lo que
/// permite pruebas de integración repetibles sin simulador real.
/// </summary>
public sealed record SyntheticOptions(
    string SimulatorId = "F1",
    SyntheticScenario Scenario = SyntheticScenario.Race,
    TimeSpan? Duration = null,
    int CarCount = 20,
    int Seed = 42)
{
    public TimeSpan EffectiveDuration => Duration ?? TimeSpan.FromMinutes(5);
    public int EffectiveCarCount => Math.Clamp(CarCount, 2, 24);
}

/// <summary>
/// Generador puro de snapshots sintéticos. No abre puertos ni toca el
/// disco: produce el mismo modelo de dominio que un adaptador real, así el
/// coordinador, la validación, la retenida y la UI ejercitan el pipeline
/// completo. Los alimentadores de CI (tests/Synthetic) siguen probando los
/// parsers por puerto; esto prueba la aplicación entera sin juego.
/// Todo snapshot lleva <see cref="SessionSnapshot.IsSynthetic"/> = true y
/// SimulatorId "SYNTHETIC": nunca se mezcla con una sesión real ni debe
/// grabarse en el historial como sesión real.
/// </summary>
public static class SyntheticSnapshotGenerator
{
    public const string AdapterId = "SYNTHETIC";
    private const double TrackLengthMeters = 5000;
    private const double LapSeconds = 90;

    public static SessionPhase PhaseFor(SyntheticScenario scenario) => scenario switch
    {
        SyntheticScenario.Qualifying => SessionPhase.Qualifying,
        SyntheticScenario.Practice => SessionPhase.Practice,
        _ => SessionPhase.Race
    };

    public static SessionSnapshot Generate(SyntheticOptions options, TimeSpan elapsed, DateTimeOffset now)
    {
        var phase = PhaseFor(options.Scenario);
        var cars = new List<CarTelemetry>(options.EffectiveCarCount);
        for (var i = 0; i < options.EffectiveCarCount; i++)
        {
            // Ritmo determinista por coche a partir de la semilla.
            var pace = 1.0 - i * 0.004 + ((options.Seed + i * 37) % 10) * 0.0004;
            var progressTotal = elapsed.TotalSeconds / LapSeconds * pace + i * 0.012;
            var progress = progressTotal - Math.Floor(progressTotal);
            var angle = progress * Math.PI * 2;
            var x = Math.Cos(angle) * 900;
            var y = Math.Sin(angle) * 600;
            var completed = (int)Math.Floor(progressTotal);
            var best = TimeSpan.FromSeconds(LapSeconds / pace);
            var isPlayer = i == Math.Min(5, options.EffectiveCarCount - 1);
            cars.Add(new CarTelemetry(
                new DriverIdentity($"synthetic-{i}", $"Piloto sintético {i + 1}", null, null,
                    $"Equipo {(char)('A' + i % 5)}", null),
                i + 1, i + 1, completed,
                completed > 0 ? best + TimeSpan.FromMilliseconds(120) : null,
                completed > 0 ? best : null,
                i == 0 ? TimeSpan.Zero : TimeSpan.FromSeconds(i * 0.85),
                x, y, 0, null)
            {
                ParticipantId = $"synthetic-car-{i}",
                RaceNumber = i + 1,
                IsPlayer = isPlayer,
                LastUpdatedAt = now,
                Position = new TelemetryPosition(PositionKind.World3D, x, y, 0, progress, DistanceUnit.Meter, "synthetic"),
                WorldPosition = new TelemetryPosition(PositionKind.World3D, x, y, 0, progress, DistanceUnit.Meter, "synthetic"),
                LapProgress = progress,
                CurrentSector = progress < 1.0 / 3 ? 1 : progress < 2.0 / 3 ? 2 : 3,
                Sector1Time = completed > 0 ? TimeSpan.FromSeconds(28 + i * 0.05) : null,
                Sector2Time = completed > 0 ? TimeSpan.FromSeconds(31 + i * 0.06) : null,
                Sector3Time = completed > 0 ? TimeSpan.FromSeconds(29 + i * 0.04) : null,
                BestSector1Time = completed > 0 ? TimeSpan.FromSeconds(27.9 + i * 0.05) : null,
                BestSector2Time = completed > 0 ? TimeSpan.FromSeconds(30.8 + i * 0.06) : null,
                BestSector3Time = completed > 0 ? TimeSpan.FromSeconds(28.8 + i * 0.04) : null,
                LeaderGap = new GapMeasurement(i * 0.85, GapKind.TimeToLeader, GapUnit.Seconds),
                IntervalGap = new GapMeasurement(i == 0 ? 0 : 0.85, GapKind.TimeToCarAhead, GapUnit.Seconds),
                SpeedKmh = 180 + (int)(Math.Sin(angle * 3 + i) * 90),
                Throttle = 0.75,
                Brake = 0,
                Gear = 6,
                DrsActive = progress is > 0.45 and < 0.55,
                TyreCompound = phase == SessionPhase.Race ? "Medio" : "Blando",
                TyreAgeLaps = Math.Max(0, completed),
                TyrePressuresBar = new[] { 1.62, 1.62, 1.45, 1.45 }
            });
        }

        var remaining = options.EffectiveDuration - elapsed;
        return new SessionSnapshot(
            AdapterId,
            $"Circuito sintético ({options.SimulatorId})",
            "Sintético",
            now,
            cars)
        {
            SessionId = $"synthetic-{options.SimulatorId}-{options.Scenario}-{options.Seed}",
            TrackId = "synthetic-track",
            Phase = phase,
            IsSynthetic = true,
            SessionDetail = $"Modo sintético · {options.Scenario}",
            TotalLaps = phase == SessionPhase.Race ? 20 : null,
            SessionTimeRemaining = remaining > TimeSpan.Zero ? remaining : TimeSpan.Zero,
            SessionElapsed = elapsed,
            TrackLengthMeters = TrackLengthMeters,
            WeatherLabel = "Despejado (sintético)",
            TrackTemperatureC = 31,
            AirTemperatureC = 24,
            FlagLabel = "Bandera verde",
            PlayerSetup = new CarSetup(32, 28, 55, 45, -3.4, -1.9, 0.05, 0.15,
                35, 12, 8, 6, 22, 38, 98, 56, 70,
                new[] { 23.5, 23.5, 21.0, 21.0 }, 0, 12.5)
        };
    }
}

/// <summary>
/// Adaptador virtual del modo sintético. Vive registrado en el coordinador
/// pero inactivo hasta que la UI arranca un escenario; al parar vuelve a
/// silencio. Escenarios de fallo: Disconnect deja de emitir a mitad,
/// CorruptData alterna snapshots inválidos (NaN) que el coordinador debe
/// rechazar sin perder el último válido, StaleData emite con timestamp
/// viejo que la frescura debe descartar.
/// </summary>
public sealed class SyntheticTelemetryAdapter : ITelemetryAdapter
{
    private readonly object _lock = new();
    private SyntheticOptions? _options;
    private DateTimeOffset _startedAt;
    private long _emitted;
    private long _rejected;

    public string SimulatorId => SyntheticSnapshotGenerator.AdapterId;
    public string DisplayName => "Sintético";
    public AdapterConnectionState State { get; private set; } = AdapterConnectionState.Disconnected;
    public string? LastError { get; private set; }
    public long PacketsReceived => Interlocked.Read(ref _emitted);
    public long PacketsRejected => Interlocked.Read(ref _rejected);
    public DateTimeOffset? LastPacketAt { get; private set; }
    public bool IsRunning { get { lock (_lock) return _options is not null; } }
    public SyntheticOptions? CurrentOptions { get { lock (_lock) return _options; } }

    public void StartScenario(SyntheticOptions options, DateTimeOffset? now = null)
    {
        lock (_lock)
        {
            _options = options;
            _startedAt = now ?? DateTimeOffset.UtcNow;
            State = AdapterConnectionState.Connected;
            LastError = null;
        }
    }

    public void StopScenario()
    {
        lock (_lock)
        {
            _options = null;
            State = AdapterConnectionState.Disconnected;
            LastError = "Modo sintético detenido";
        }
    }

    public Task StartAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    public Task StopAsync(CancellationToken cancellationToken)
    {
        StopScenario();
        return Task.CompletedTask;
    }

    public ValueTask<SessionSnapshot?> ReadLatestAsync(CancellationToken cancellationToken)
    {
        SyntheticOptions? options;
        DateTimeOffset startedAt;
        lock (_lock) { options = _options; startedAt = _startedAt; }
        if (options is null)
            return ValueTask.FromResult<SessionSnapshot?>(null);

        var now = DateTimeOffset.UtcNow;
        var elapsed = now - startedAt;
        if (elapsed >= options.EffectiveDuration)
        {
            StopScenario();
            LastError = "Escenario sintético terminado";
            return ValueTask.FromResult<SessionSnapshot?>(null);
        }

        if (options.Scenario == SyntheticScenario.Disconnect &&
            elapsed > options.EffectiveDuration * 0.4)
        {
            State = AdapterConnectionState.Disconnected;
            LastError = "Desconexión sintética simulada";
            return ValueTask.FromResult<SessionSnapshot?>(null);
        }

        var snapshot = SyntheticSnapshotGenerator.Generate(options, elapsed, now);
        if (options.Scenario == SyntheticScenario.StaleData)
            snapshot = snapshot with { SourceTimestamp = now - TimeSpan.FromSeconds(30) };
        if (options.Scenario == SyntheticScenario.CorruptData && Interlocked.Read(ref _emitted) % 2 == 1)
        {
            Interlocked.Increment(ref _rejected);
            var cars = new List<CarTelemetry>(snapshot.Cars);
            cars[0] = cars[0] with { WorldX = double.NaN };
            snapshot = snapshot with { Cars = cars };
        }

        Interlocked.Increment(ref _emitted);
        LastPacketAt = now;
        State = AdapterConnectionState.Connected;
        return ValueTask.FromResult<SessionSnapshot?>(snapshot);
    }

    public ValueTask DisposeAsync()
    {
        StopScenario();
        return ValueTask.CompletedTask;
    }
}
