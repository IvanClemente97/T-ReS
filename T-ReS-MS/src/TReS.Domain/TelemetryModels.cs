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
