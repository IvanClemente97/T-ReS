using System;
using System.Collections.Generic;

namespace TReS.Domain;

public sealed record DriverIdentity(
    string DriverId,
    string DisplayName,
    string? CarModel,
    string? Manufacturer,
    string? TeamName,
    string? VehicleClass);

public sealed record CarTelemetry(
    DriverIdentity Driver,
    int? OverallPosition,
    int? ClassPosition,
    int? CompletedLaps,
    TimeSpan? LastLap,
    TimeSpan? BestLap,
    TimeSpan? GapToLeader,
    double? WorldX,
    double? WorldY,
    double? WorldZ,
    string? TeamColor)
{
    /// <summary>Stable simulator entry/car identity; unlike DriverId it survives driver swaps.</summary>
    public string? ParticipantId { get; init; }

    /// <summary>Competition number printed on the car, when the simulator exposes it.</summary>
    public int? RaceNumber { get; init; }

    public bool IsPlayer { get; init; }

    public DateTimeOffset? LastUpdatedAt { get; init; }

    /// <summary>Explicit, typed position. Prefer this over the legacy WorldX/Y/Z fields.</summary>
    public TelemetryPosition? Position { get; init; }

    /// <summary>Gap with declared meaning and unit. Prefer this over the legacy GapToLeader field.</summary>
    public GapMeasurement? Gap { get; init; }

    /// <summary>Gap to the race/session leader, when the source provides or allows deriving it.</summary>
    public GapMeasurement? LeaderGap { get; init; }

    /// <summary>Interval to the car immediately ahead (the next car to overtake).</summary>
    public GapMeasurement? IntervalGap { get; init; }

    /// <summary>
    /// World/track-plane coordinates when the primary <see cref="Position"/> carries
    /// lap progress instead. Lets consumers draw a real map and learn a track
    /// outline without losing normalized progress.
    /// </summary>
    public TelemetryPosition? WorldPosition { get; init; }

    /// <summary>Normalized lap progress 0..1 when known, regardless of position kind.</summary>
    public double? LapProgress { get; init; }

    /// <summary>Current sector, 1-based (1, 2 or 3), when the source reports it.</summary>
    public int? CurrentSector { get; init; }

    /// <summary>Sector 1 time. Source semantics (current lap vs last completed lap) are documented per adapter.</summary>
    public TimeSpan? Sector1Time { get; init; }

    /// <summary>Sector 2 time; see <see cref="Sector1Time"/>.</summary>
    public TimeSpan? Sector2Time { get; init; }

    /// <summary>Sector 3 time; see <see cref="Sector1Time"/>.</summary>
    public TimeSpan? Sector3Time { get; init; }

    /// <summary>Instantaneous speed in km/h, when the source reports it.</summary>
    public int? SpeedKmh { get; init; }

    /// <summary>Throttle application, 0..1.</summary>
    public double? Throttle { get; init; }

    /// <summary>Brake application, 0..1.</summary>
    public double? Brake { get; init; }

    /// <summary>Selected gear: -1 = reverse, 0 = neutral, 1..8 forward.</summary>
    public int? Gear { get; init; }

    /// <summary>Whether DRS is open/active right now (not merely available).</summary>
    public bool? DrsActive { get; init; }

    /// <summary>Visual tyre compound label (e.g. Blando/Medio/Duro/Intermedio/Lluvia), when known.</summary>
    public string? TyreCompound { get; init; }

    /// <summary>Age of the fitted tyre set in laps.</summary>
    public int? TyreAgeLaps { get; init; }

    /// <summary>
    /// Tyre pressures in bar in FL, FR, RL, RR order (front-left, front-right,
    /// rear-left, rear-right), or null when the source does not report them reliably.
    /// </summary>
    public IReadOnlyList<double>? TyrePressuresBar { get; init; }

    /// <summary>Best sector 1 of the session (completed laps only), when known.</summary>
    public TimeSpan? BestSector1Time { get; init; }

    /// <summary>Best sector 2 of the session (completed laps only), when known.</summary>
    public TimeSpan? BestSector2Time { get; init; }

    /// <summary>Best sector 3 of the session (completed laps only), when known.</summary>
    public TimeSpan? BestSector3Time { get; init; }

    /// <summary>Pit stops made so far, when the source reports them.</summary>
    public int? PitStops { get; init; }

    /// <summary>Fuel in tank in kg (player car in F1), when reported.</summary>
    public double? FuelInTankKg { get; init; }

    /// <summary>Estimated laps of fuel remaining (player car in F1), when reported.</summary>
    public double? FuelRemainingLaps { get; init; }

    /// <summary>Current front brake bias percent (player car in F1), when reported.</summary>
    public int? FrontBrakeBiasPercent { get; init; }

    /// <summary>Steering input, -1 (full left) to 1 (full right), when reported.</summary>
    public double? Steering { get; init; }

    /// <summary>Lateral G force, when reported (F1 Motion).</summary>
    public double? GForceLateral { get; init; }

    /// <summary>Longitudinal G force (negative under braking), when reported.</summary>
    public double? GForceLongitudinal { get; init; }

    /// <summary>Vertical G force; spikes hint at kerbs/bumps. When reported.</summary>
    public double? GForceVertical { get; init; }

    /// <summary>Tyre surface temperatures °C in FL, FR, RL, RR order, when reported.</summary>
    public IReadOnlyList<double>? TyreSurfaceTempsC { get; init; }

    /// <summary>Tyre inner (carcass) temperatures °C in FL, FR, RL, RR order, when reported.</summary>
    public IReadOnlyList<double>? TyreInnerTempsC { get; init; }

    /// <summary>Brake temperatures °C in FL, FR, RL, RR order, when reported.</summary>
    public IReadOnlyList<double>? BrakeTempsC { get; init; }

    /// <summary>Tyre wear percent in FL, FR, RL, RR order (F1 Car Damage), when reported.</summary>
    public IReadOnlyList<double>? TyreWearPercent { get; init; }

    /// <summary>Fuel in tank in litres when the simulator reports volume (LMU/rF2/AMS2/AC), never converted to kg.</summary>
    public double? FuelLiters { get; init; }

    /// <summary>Fuel/battery fraction percent when reported as a fraction (ISI scoring mFuelFraction).</summary>
    public double? FuelFractionPercent { get; init; }

    /// <summary>LMU virtual energy percent, when reported. Not fuel and never presented as fuel.</summary>
    public double? VirtualEnergyPercent { get; init; }

    /// <summary>True when the simulator reports the car in pit lane/garage.</summary>
    public bool? InPits { get; init; }
}

/// <summary>
/// Player car setup exactly as reported by the simulator (F1 Car Setups
/// packet). Read-only: telemetry cannot apply changes to the game, the
/// driver applies any recommended adjustment in the garage. Tyre pressures
/// are the setup pressures in psi in FL, FR, RL, RR order. EngineBraking is
/// null in UDP format 2023, which does not carry the field.
/// </summary>
public sealed record CarSetup(
    int FrontWing,
    int RearWing,
    int DifferentialOnThrottlePercent,
    int DifferentialOffThrottlePercent,
    double FrontCamberDegrees,
    double RearCamberDegrees,
    double FrontToeDegrees,
    double RearToeDegrees,
    int FrontSuspension,
    int RearSuspension,
    int FrontAntiRollBar,
    int RearAntiRollBar,
    int FrontRideHeight,
    int RearRideHeight,
    int BrakePressurePercent,
    int BrakeBiasPercent,
    int? EngineBrakingPercent,
    IReadOnlyList<double> TyrePressuresPsi,
    int Ballast,
    double FuelLoadKg)
{
    /// <summary>Front wing value planned for the next pit stop, when reported.</summary>
    public double? NextFrontWing { get; init; }
}

public sealed record SessionSnapshot(
    string SimulatorId,
    string? TrackName,
    string? TrackLayout,
    DateTimeOffset SourceTimestamp,
    IReadOnlyList<CarTelemetry> Cars)
{
    public string? SessionId { get; init; }

    /// <summary>
    /// True only for the integrated synthetic mode (EPIC-5). Synthetic
    /// snapshots must never be recorded as a real session nor used to
    /// learn a real track outline.
    /// </summary>
    public bool IsSynthetic { get; init; }
    public string? TrackId { get; init; }
    public bool IsProvisional { get; init; }
    public SessionPhase Phase { get; init; } = SessionPhase.Unknown;

    /// <summary>Total race laps, when the session is lap-limited and the source reports it.</summary>
    public int? TotalLaps { get; init; }

    /// <summary>Session time remaining, when the source reports it.</summary>
    public TimeSpan? SessionTimeRemaining { get; init; }

    /// <summary>Session time elapsed (duration minus remaining), when both are known.</summary>
    public TimeSpan? SessionElapsed { get; init; }

    /// <summary>
    /// Player's completed lap times in this session, chronological order.
    /// Empty when no completed lap is known yet; reset when the session changes.
    /// </summary>
    public IReadOnlyList<TimeSpan> PlayerLapHistory { get; init; } = Array.Empty<TimeSpan>();

    /// <summary>
    /// Player car setup when the source reports it (F1 Car Setups). Rival
    /// setups are never exposed here: in multiplayer the game blanks them
    /// and they are not reliable truth.
    /// </summary>
    public CarSetup? PlayerSetup { get; init; }

    /// <summary>
    /// Fine session detail inside <see cref="Phase"/> when known, e.g.
    /// "Q1", "Q2", "Q3", "Clasificación corta", "Sprint". Null when the
    /// source only gives the coarse phase.
    /// </summary>
    public string? SessionDetail { get; init; }

    /// <summary>Track length in metres when the source reports it (F1 Session).</summary>
    public double? TrackLengthMeters { get; init; }

    /// <summary>Weather label when reported (F1 Session). F1 UDP has no wind data.</summary>
    public string? WeatherLabel { get; init; }

    public int? TrackTemperatureC { get; init; }
    public int? AirTemperatureC { get; init; }

    /// <summary>Flag/safety-car label when reported, e.g. "Bandera verde", "Safety car".</summary>
    public string? FlagLabel { get; init; }

    /// <summary>Session events accumulated so far (F1 Event packet), chronological.</summary>
    public IReadOnlyList<SessionEventRecord> Events { get; init; } = Array.Empty<SessionEventRecord>();

    /// <summary>Official final classification when the game sent it (F1 PacketId 8); null before that.</summary>
    public IReadOnlyList<FinalClassificationEntry>? FinalClassification { get; init; }

    /// <summary>Player tyre sets when reported (F1 Tyre Sets, PacketId 12).</summary>
    public IReadOnlyList<TyreSetSummary> PlayerTyreSets { get; init; } = Array.Empty<TyreSetSummary>();

    /// <summary>Completed laps per participant id (Session History), for history recording.</summary>
    public IReadOnlyDictionary<string, IReadOnlyList<LapRecord>> LapHistoryByParticipant { get; init; } =
        new Dictionary<string, IReadOnlyList<LapRecord>>();

    /// <summary>UDP packet format in use (F1: 2023-2026), when known.</summary>
    public int? PacketFormat { get; init; }
}

public enum AdapterConnectionState
{
    NotImplemented,
    Disconnected,
    Connecting,
    Connected,
    Faulted
}

public sealed record AdapterStatus(
    string SimulatorId,
    string DisplayName,
    AdapterConnectionState State,
    string? Detail);
