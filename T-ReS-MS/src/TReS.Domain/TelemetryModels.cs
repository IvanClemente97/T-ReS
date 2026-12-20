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
}

public sealed record SessionSnapshot(
    string SimulatorId,
    string? TrackName,
    string? TrackLayout,
    DateTimeOffset SourceTimestamp,
    IReadOnlyList<CarTelemetry> Cars)
{
    public string? SessionId { get; init; }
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
