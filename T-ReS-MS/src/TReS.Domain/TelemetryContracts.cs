using System;

namespace TReS.Domain;

/// <summary>Describes what a position value actually represents; world coordinates and track projections are never interchangeable.</summary>
public enum PositionKind
{
    World3D,
    TrackLocal2D,
    TrackProgress
}

public enum DistanceUnit
{
    Meter,
    Kilometer,
    Foot
}

public enum GapKind
{
    TimeToLeader,
    TimeToCarAhead,
    DistanceToLeader,
    DistanceToCarAhead,
    LapsToLeader,
    ProgressToLeader
}

public enum GapUnit
{
    Seconds,
    Meters,
    Kilometers,
    Laps,
    TrackProgress
}

public enum SessionPhase
{
    Unknown,
    Practice,
    Qualifying,
    Race,
    Warmup,
    Hotlap,
    TimeAttack,
    Finished
}

public sealed record TelemetryPosition(
    PositionKind Kind,
    double? X,
    double? Y,
    double? Z,
    double? Progress,
    DistanceUnit? Unit,
    string? CoordinateSystem);

public sealed record GapMeasurement(
    double Value,
    GapKind Kind,
    GapUnit Unit);

/// <summary>Provenance timestamps allow consumers to distinguish capture time from local receive time.</summary>
public sealed record FieldProvenance(
    string Source,
    DateTimeOffset CapturedAt,
    DateTimeOffset ReceivedAt);

public sealed record TelemetryField<T>(
    T Value,
    FieldProvenance Provenance);
