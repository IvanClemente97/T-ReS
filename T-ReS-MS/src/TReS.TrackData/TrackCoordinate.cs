namespace TReS.TrackData;

public readonly record struct TrackCoordinate(double X, double Y);

public sealed record TrackDefinition(
    string SimulatorId,
    string TrackId,
    string DisplayName,
    string? Layout,
    IReadOnlyList<TrackCoordinate> Centerline)
{
    public TrackMapCalibration? Calibration { get; init; }
}
