namespace TReS.Domain;
public sealed record DriverIdentity(string DriverId, string DisplayName, string? CarModel, string? Manufacturer, string? TeamName, string? VehicleClass);
public sealed record CarTelemetry(DriverIdentity Driver, int? OverallPosition, int? ClassPosition, int? CompletedLaps, TimeSpan? LastLap, TimeSpan? BestLap, TimeSpan? GapToLeader, double? WorldX, double? WorldY, double? WorldZ, string? TeamColor);
public sealed record SessionSnapshot(string SimulatorId, string? TrackName, string? TrackLayout, DateTimeOffset SourceTimestamp, IReadOnlyList<CarTelemetry> Cars);
public enum AdapterConnectionState { NotImplemented, Disconnected, Connecting, Connected, Faulted }
public sealed record AdapterStatus(string SimulatorId, string DisplayName, AdapterConnectionState State, string? Detail);
