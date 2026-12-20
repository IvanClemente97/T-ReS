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

    /// <summary>
    /// Learned from a driven trajectory for one exact simulator/circuit/layout.
    /// Unlike a user-supplied layout-agnostic definition, a learned outline is
    /// only ever applied to that exact layout.
    /// </summary>
    public bool IsLearnedOutline { get; init; }
}
