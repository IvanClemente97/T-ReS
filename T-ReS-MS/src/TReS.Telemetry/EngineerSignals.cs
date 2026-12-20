using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using TReS.Domain;

namespace TReS.Telemetry;

/// <summary>
/// Symptom Ivan reports with the quick buttons. Telemetry alone cannot
/// always tell understeer from oversteer, so the driver's word refines the
/// recommendation instead of the engineer guessing.
/// </summary>
public enum DriverSymptom
{
    None,
    Understeer,
    Oversteer,
    Wheelspin,
    BrakeLocking
}

public enum TrackProfileKind
{
    Learning,
    HighDownforce,
    LowDragStraights,
    StopAndGo,
    FastFlowing,
    Balanced
}

/// <summary>
/// Circuit profile inferred from Ivan's own trace, never from a hardcoded
/// track list: the same rules classify any circuit he drives. The
/// justification carries the numbers that produced the label.
/// </summary>
public sealed record TrackProfile(
    TrackProfileKind Kind,
    string Label,
    string Justification)
{
    public bool IsLearning => Kind == TrackProfileKind.Learning;

    public static TrackProfile LearningProfile(int samples) => new(
        TrackProfileKind.Learning,
        "perfil aprendiendo",
        samples <= 0
            ? "da una vuelta completa para que el ingeniero conozca el circuito"
            : $"da una vuelta completa para cerrar el perfil ({samples} muestras de traza)");
}

/// <summary>One decimated player trace sample (about 20 Hz).</summary>
public sealed record PlayerTraceSample(
    DateTimeOffset At,
    int? Lap,
    double SpeedKmh,
    double Throttle,
    double Brake,
    double? Steering,
    bool Drs,
    double? GForceLateral,
    double? GForceLongitudinal,
    double? GForceVertical,
    IReadOnlyList<double>? TyreSurfaceTempsC,
    IReadOnlyList<double>? TyreInnerTempsC,
    IReadOnlyList<double>? BrakeTempsC,
    IReadOnlyList<double>? TyreWearPercent,
    IReadOnlyList<double>? TyrePressuresBar);

/// <summary>
/// Driving signals derived from the player's real trace. Percentages are
/// over moving samples (speed at least 50 km/h) of the recent laps.
/// Everything is measured or a labelled proxy; null means the source did
/// not report it, never an invented value.
/// </summary>
public sealed record PlayerDrivingSignals(
    int Samples,
    int LapsObserved,
    double? TopSpeedKmh,
    double? TopSpeedNoDrsKmh,
    double? AverageSpeedKmh,
    double? FullThrottlePercent,
    double? BrakingPercent,
    double? PartialThrottleLowSpeedPercent,
    double? BrakeEventsPerLap,
    double? HardBrakingEventsPerLap,
    double? LockingProxyEventsPerLap,
    double? SteeringCorrectionsPerMinute,
    double? AverageAbsSteeringFast,
    double? MaxLateralG,
    double? AverageCorneringLateralG,
    double? KerbSpikesPerLap,
    double? SlowCornersPerLap,
    double? MediumCornersPerLap,
    double? FastCornersPerLap,
    double? FrontSurfaceTempC,
    double? RearSurfaceTempC,
    double? FrontInnerTempC,
    double? RearInnerTempC,
    double? FrontBrakeTempC,
    double? RearBrakeTempC,
    double? FrontWearPercent,
    double? RearWearPercent,
    double? FrontHotPressurePsi,
    double? RearHotPressurePsi)
{
    public bool HasEnoughData => Samples >= 400 && LapsObserved >= 1;

    public static PlayerDrivingSignals Empty { get; } = new(
        0, 0, null, null, null, null, null, null, null, null, null, null,
        null, null, null, null, null, null, null, null, null, null, null,
        null, null, null, null, null, null);
}

/// <summary>
/// Records the player's trace decimated to about 20 Hz with bounded
/// memory, across session phases of the same circuit (qualifying trace
/// still describes the track in the race). Reset only when simulator or
/// circuit changes. Observing is cheap and safe at snapshot rate; the
/// 60 Hz map never waits for this.
/// </summary>
public sealed class PlayerTraceRecorder
{
    private const int MaxSamples = 40_000;
    private static readonly TimeSpan SampleInterval = TimeSpan.FromMilliseconds(50);

    private readonly List<PlayerTraceSample> _samples = new();
    private string? _trackKey;
    private DateTimeOffset _lastSampleAt = DateTimeOffset.MinValue;
    private int? _firstLap;
    private int? _lastLap;

    public int SampleCount => _samples.Count;

    public void Reset()
    {
        _samples.Clear();
        _trackKey = null;
        _lastSampleAt = DateTimeOffset.MinValue;
        _firstLap = null;
        _lastLap = null;
    }

    public void Observe(SessionSnapshot snapshot, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        var trackKey = $"{snapshot.SimulatorId}|{snapshot.TrackId}|{snapshot.TrackName}|{snapshot.TrackLayout}";
        if (_trackKey is not null && trackKey != _trackKey)
            Reset();
        _trackKey = trackKey;

        if (now - _lastSampleAt < SampleInterval)
            return;
        var player = snapshot.Cars.FirstOrDefault(car => car.IsPlayer);
        if (player?.SpeedKmh is not int speed || player.Throttle is not double throttle ||
            player.Brake is not double brake)
            return;
        _lastSampleAt = now;
        _firstLap ??= player.CompletedLaps;
        if (player.CompletedLaps is int lap)
            _lastLap = lap;
        _samples.Add(new PlayerTraceSample(
            now,
            player.CompletedLaps,
            speed,
            throttle,
            brake,
            player.Steering,
            player.DrsActive == true,
            player.GForceLateral,
            player.GForceLongitudinal,
            player.GForceVertical,
            player.TyreSurfaceTempsC,
            player.TyreInnerTempsC,
            player.BrakeTempsC,
            player.TyreWearPercent,
            player.TyrePressuresBar));
        if (_samples.Count > MaxSamples)
            _samples.RemoveRange(0, MaxSamples / 4);
    }

    public PlayerDrivingSignals Signals() =>
        EngineerSignalAnalyzer.Compute(_samples, LapsObserved());

    public TrackProfile Profile() =>
        EngineerSignalAnalyzer.ClassifyProfile(Signals());

    private int LapsObserved() =>
        _firstLap is int first && _lastLap is int last && last > first
            ? last - first
            : _samples.Count >= 1200 ? 1 : 0;
}

public static class EngineerSignalAnalyzer
{
    public static PlayerDrivingSignals Compute(
        IReadOnlyList<PlayerTraceSample> allSamples, int lapsObserved)
    {
        ArgumentNullException.ThrowIfNull(allSamples);
        if (allSamples.Count == 0)
            return PlayerDrivingSignals.Empty;

        // Recent window: last three laps when lap numbers exist, else the
        // last ten minutes of trace. Old setup behaviour must not dilute
        // what the car is doing now.
        var maxLap = allSamples.Max(sample => sample.Lap ?? -1);
        var window = maxLap >= 0
            ? allSamples.Where(sample => sample.Lap is null || sample.Lap >= maxLap - 2).ToArray()
            : allSamples.Skip(Math.Max(0, allSamples.Count - 12_000)).ToArray();
        var moving = window.Where(sample => sample.SpeedKmh >= 50).ToArray();
        if (moving.Length == 0)
            return PlayerDrivingSignals.Empty with { Samples = window.Length, LapsObserved = lapsObserved };

        var laps = Math.Max(1, lapsObserved);
        double Percent(Func<PlayerTraceSample, bool> predicate) =>
            100.0 * moving.Count(predicate) / moving.Length;

        var brakeEvents = 0;
        var hardBraking = 0;
        var lockingProxy = 0;
        var steeringCorrections = 0;
        var kerbSpikes = 0;
        var previousBraking = false;
        var previousHard = false;
        var previousLocking = false;
        var previousKerb = false;
        var previousSteeringSign = 0;
        for (var i = 0; i < window.Length; i++)
        {
            var sample = window[i];
            var braking = sample.Brake > 0.5 && sample.SpeedKmh >= 50;
            if (braking && !previousBraking)
                brakeEvents++;
            previousBraking = braking;

            var hard = sample.GForceLongitudinal is double gLong && gLong < -3.2;
            if (hard && !previousHard)
                hardBraking++;
            previousHard = hard;

            // Locking proxy: full brake at low speed with speed collapsing
            // far faster than the car can decelerate cleanly. Labelled a
            // proxy in the UI; it is not a wheel-speed measurement.
            var locking = false;
            if (i > 0 && sample.Brake > 0.8 && sample.SpeedKmh is >= 50 and < 140)
            {
                var dt = (sample.At - window[i - 1].At).TotalSeconds;
                if (dt is > 0 and < 0.5)
                {
                    var decelKmhPerSecond = (window[i - 1].SpeedKmh - sample.SpeedKmh) / dt;
                    locking = decelKmhPerSecond > 55;
                }
            }

            if (locking && !previousLocking)
                lockingProxy++;
            previousLocking = locking;

            var kerb = sample.GForceVertical is double gVert && Math.Abs(gVert) > 2.2 &&
                       sample.SpeedKmh >= 80;
            if (kerb && !previousKerb)
                kerbSpikes++;
            previousKerb = kerb;

            if (sample.Steering is double steering && sample.SpeedKmh > 80 &&
                Math.Abs(steering) > 0.15)
            {
                var sign = Math.Sign(steering);
                if (previousSteeringSign != 0 && sign != previousSteeringSign)
                    steeringCorrections++;
                previousSteeringSign = sign;
            }
        }

        var minutes = Math.Max(0.1,
            (window[^1].At - window[0].At).TotalMinutes);
        var (slow, medium, fast) = CornerCounts(window);
        var corneringG = moving
            .Where(sample => sample.GForceLateral is double g && Math.Abs(g) > 1.0)
            .Select(sample => Math.Abs(sample.GForceLateral!.Value))
            .ToArray();
        var fastSteering = moving
            .Where(sample => sample.SpeedKmh > 180 && sample.Steering is not null)
            .Select(sample => Math.Abs(sample.Steering!.Value))
            .ToArray();
        var latestWear = window.LastOrDefault(sample => sample.TyreWearPercent is { Count: 4 });
        var latestPressures = window.LastOrDefault(sample => sample.TyrePressuresBar is { Count: 4 });

        return new PlayerDrivingSignals(
            window.Length,
            lapsObserved,
            moving.Max(sample => sample.SpeedKmh),
            moving.Where(sample => !sample.Drs)
                .Select(sample => (double?)sample.SpeedKmh).DefaultIfEmpty().Max(),
            moving.Average(sample => sample.SpeedKmh),
            Percent(sample => sample.Throttle > 0.95),
            Percent(sample => sample.Brake > 0.1),
            Percent(sample => sample.SpeedKmh < 170 &&
                              sample.Throttle is > 0.15 and < 0.85),
            brakeEvents / (double)laps,
            hardBraking / (double)laps,
            lockingProxy / (double)laps,
            steeringCorrections / minutes,
            fastSteering.Length > 0 ? fastSteering.Average() : null,
            corneringG.Length > 0 ? corneringG.Max() : null,
            corneringG.Length > 0 ? corneringG.Average() : null,
            kerbSpikes / (double)laps,
            slow / (double)laps,
            medium / (double)laps,
            fast / (double)laps,
            AxleAverage(moving, sample => sample.TyreSurfaceTempsC, front: true),
            AxleAverage(moving, sample => sample.TyreSurfaceTempsC, front: false),
            AxleAverage(moving, sample => sample.TyreInnerTempsC, front: true),
            AxleAverage(moving, sample => sample.TyreInnerTempsC, front: false),
            AxleAverage(moving, sample => sample.BrakeTempsC, front: true),
            AxleAverage(moving, sample => sample.BrakeTempsC, front: false),
            latestWear is null ? null : (latestWear.TyreWearPercent![0] + latestWear.TyreWearPercent[1]) / 2,
            latestWear is null ? null : (latestWear.TyreWearPercent![2] + latestWear.TyreWearPercent[3]) / 2,
            latestPressures is null ? null : (latestPressures.TyrePressuresBar![0] + latestPressures.TyrePressuresBar[1]) / 2 / 0.0689476,
            latestPressures is null ? null : (latestPressures.TyrePressuresBar![2] + latestPressures.TyrePressuresBar[3]) / 2 / 0.0689476);
    }

    private static double? AxleAverage(
        IReadOnlyList<PlayerTraceSample> samples,
        Func<PlayerTraceSample, IReadOnlyList<double>?> select,
        bool front)
    {
        var values = samples
            .Select(select)
            .Where(list => list is { Count: 4 })
            .Select(list => front ? (list![0] + list[1]) / 2 : (list![2] + list[3]) / 2)
            .Where(value => value > 0)
            .ToArray();
        return values.Length > 0 ? values.Average() : null;
    }

    // Corners from speed minima: a local minimum well below the speed
    // before/after it, at least 2.5 s from the previous one. Slow <120,
    // medium 120-200, fast >200 km/h at the apex.
    private static (int Slow, int Medium, int Fast) CornerCounts(
        IReadOnlyList<PlayerTraceSample> window)
    {
        var slow = 0;
        var medium = 0;
        var fast = 0;
        var lastCornerAt = DateTimeOffset.MinValue;
        for (var i = 10; i < window.Count - 10; i++)
        {
            var speed = window[i].SpeedKmh;
            if (speed < 50 || window[i].At - lastCornerAt < TimeSpan.FromSeconds(2.5))
                continue;
            var isMinimum = true;
            for (var j = i - 10; j <= i + 10; j++)
            {
                if (window[j].SpeedKmh < speed - 1)
                {
                    isMinimum = false;
                    break;
                }
            }

            if (!isMinimum)
                continue;
            var before = window.Skip(Math.Max(0, i - 60)).Take(50).Max(sample => sample.SpeedKmh);
            var after = window.Skip(i + 10).Take(50).Max(sample => sample.SpeedKmh);
            if (Math.Max(before, after) - speed < 35)
                continue;
            lastCornerAt = window[i].At;
            if (speed < 120) slow++;
            else if (speed < 200) medium++;
            else fast++;
        }

        return (slow, medium, fast);
    }

    public static TrackProfile ClassifyProfile(PlayerDrivingSignals signals)
    {
        ArgumentNullException.ThrowIfNull(signals);
        if (!signals.HasEnoughData)
            return TrackProfile.LearningProfile(signals.Samples);

        string Num(double? value, string format) =>
            value is double number
                ? number.ToString(format, CultureInfo.InvariantCulture)
                : "—";
        var facts =
            $"punta {Num(signals.TopSpeedKmh, "0")} km/h · media {Num(signals.AverageSpeedKmh, "0")} · " +
            $"a fondo {Num(signals.FullThrottlePercent, "0")}% · frenando {Num(signals.BrakingPercent, "0")}% · " +
            $"curvas/vuelta lentas {Num(signals.SlowCornersPerLap, "0")} medias {Num(signals.MediumCornersPerLap, "0")} " +
            $"rápidas {Num(signals.FastCornersPerLap, "0")}" +
            (signals.AverageCorneringLateralG is double g
                ? $" · G lateral medio en curva {g.ToString("0.0", CultureInfo.InvariantCulture)}"
                : string.Empty) +
            (signals.KerbSpikesPerLap is double kerbs && kerbs >= 6
                ? $" · pianos/baches frecuentes ({kerbs.ToString("0", CultureInfo.InvariantCulture)}/vuelta, proxy G vertical)"
                : string.Empty);

        var full = signals.FullThrottlePercent ?? 0;
        var braking = signals.BrakingPercent ?? 0;
        var average = signals.AverageSpeedKmh ?? 0;
        var slow = signals.SlowCornersPerLap ?? 0;
        var medium = signals.MediumCornersPerLap ?? 0;
        var fast = signals.FastCornersPerLap ?? 0;
        var latG = signals.AverageCorneringLateralG ?? 0;

        // Scored classification; the winning label must also clear its own
        // evidence bar, otherwise the circuit is honestly "equilibrado".
        var scores = new (TrackProfileKind Kind, string Label, double Score)[]
        {
            (TrackProfileKind.LowDragStraights, "rectas y baja carga (drag manda)",
                (full >= 60 ? 2 : 0) + ((signals.TopSpeedKmh ?? 0) >= 315 ? 2 : 0) +
                (braking <= 12 ? 1 : 0) + (slow + medium <= 6 ? 1 : 0)),
            (TrackProfileKind.StopAndGo, "stop&go: tracción y frenada",
                (slow >= 4 ? 2 : 0) + (braking >= 17 ? 2 : 0) +
                (average <= 195 ? 1 : 0) + ((signals.HardBrakingEventsPerLap ?? 0) >= 4 ? 1 : 0)),
            (TrackProfileKind.HighDownforce, "alta carga aerodinámica",
                (latG >= 2.1 ? 2 : 0) + (medium + fast >= 7 ? 2 : 0) +
                (full <= 56 ? 1 : 0) + (average >= 190 ? 1 : 0)),
            (TrackProfileKind.FastFlowing, "fluido rápido",
                (average >= 210 ? 2 : 0) + (fast >= 4 ? 2 : 0) +
                (slow <= 2 ? 1 : 0) + (braking <= 13 ? 1 : 0))
        };
        var best = scores.OrderByDescending(score => score.Score).First();
        return best.Score >= 4
            ? new TrackProfile(best.Kind, best.Label, facts)
            : new TrackProfile(TrackProfileKind.Balanced, "equilibrado", facts);
    }
}
