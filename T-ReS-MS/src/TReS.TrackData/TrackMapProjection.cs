using System;

namespace TReS.TrackData;

/// <summary>A calibration point linking simulator world X/Z coordinates to a track-map coordinate.</summary>
public sealed record WorldMapAnchor(double WorldX, double WorldZ, TrackCoordinate MapCoordinate);

/// <summary>Three non-collinear anchors define an affine world-to-map transform for one simulator/track/layout.</summary>
public sealed record TrackMapCalibration(
    string SimulatorId,
    string TrackId,
    string? Layout,
    IReadOnlyList<WorldMapAnchor> Anchors);

public sealed class TrackMapTransform
{
    private readonly double _a;
    private readonly double _b;
    private readonly double _c;
    private readonly double _d;
    private readonly double _e;
    private readonly double _f;

    private TrackMapTransform(double a, double b, double c, double d, double e, double f)
    {
        _a = a;
        _b = b;
        _c = c;
        _d = d;
        _e = e;
        _f = f;
    }

    public static bool TryCreate(TrackMapCalibration calibration, out TrackMapTransform? transform)
    {
        ArgumentNullException.ThrowIfNull(calibration);
        transform = null;

        if (string.IsNullOrWhiteSpace(calibration.SimulatorId) ||
            string.IsNullOrWhiteSpace(calibration.TrackId) ||
            calibration.Anchors is null ||
            calibration.Anchors.Count != 3)
            return false;

        var p1 = calibration.Anchors[0];
        var p2 = calibration.Anchors[1];
        var p3 = calibration.Anchors[2];

        if (!double.IsFinite(p1.WorldX) || !double.IsFinite(p1.WorldZ) ||
            !double.IsFinite(p2.WorldX) || !double.IsFinite(p2.WorldZ) ||
            !double.IsFinite(p3.WorldX) || !double.IsFinite(p3.WorldZ) ||
            !double.IsFinite(p1.MapCoordinate.X) || !double.IsFinite(p1.MapCoordinate.Y) ||
            !double.IsFinite(p2.MapCoordinate.X) || !double.IsFinite(p2.MapCoordinate.Y) ||
            !double.IsFinite(p3.MapCoordinate.X) || !double.IsFinite(p3.MapCoordinate.Y))
            return false;

        var determinant =
            p1.WorldX * (p2.WorldZ - p3.WorldZ) +
            p2.WorldX * (p3.WorldZ - p1.WorldZ) +
            p3.WorldX * (p1.WorldZ - p2.WorldZ);

        if (!double.IsFinite(determinant) || Math.Abs(determinant) < 1e-10)
            return false;

        var a = (p1.MapCoordinate.X * (p2.WorldZ - p3.WorldZ) +
                 p2.MapCoordinate.X * (p3.WorldZ - p1.WorldZ) +
                 p3.MapCoordinate.X * (p1.WorldZ - p2.WorldZ)) / determinant;
        var b = (p1.WorldX * (p2.MapCoordinate.X - p3.MapCoordinate.X) +
                 p2.WorldX * (p3.MapCoordinate.X - p1.MapCoordinate.X) +
                 p3.WorldX * (p1.MapCoordinate.X - p2.MapCoordinate.X)) / determinant;
        var c = (p1.MapCoordinate.X * (p2.WorldX * p3.WorldZ - p3.WorldX * p2.WorldZ) +
                 p2.MapCoordinate.X * (p3.WorldX * p1.WorldZ - p1.WorldX * p3.WorldZ) +
                 p3.MapCoordinate.X * (p1.WorldX * p2.WorldZ - p2.WorldX * p1.WorldZ)) / determinant;

        var d = (p1.MapCoordinate.Y * (p2.WorldZ - p3.WorldZ) +
                 p2.MapCoordinate.Y * (p3.WorldZ - p1.WorldZ) +
                 p3.MapCoordinate.Y * (p1.WorldZ - p2.WorldZ)) / determinant;
        var e = (p1.WorldX * (p2.MapCoordinate.Y - p3.MapCoordinate.Y) +
                 p2.WorldX * (p3.MapCoordinate.Y - p1.MapCoordinate.Y) +
                 p3.WorldX * (p1.MapCoordinate.Y - p2.MapCoordinate.Y)) / determinant;
        var f = (p1.MapCoordinate.Y * (p2.WorldX * p3.WorldZ - p3.WorldX * p2.WorldZ) +
                 p2.MapCoordinate.Y * (p3.WorldX * p1.WorldZ - p1.WorldX * p3.WorldZ) +
                 p3.MapCoordinate.Y * (p1.WorldX * p2.WorldZ - p2.WorldX * p1.WorldZ)) / determinant;

        if (!double.IsFinite(a) || !double.IsFinite(b) || !double.IsFinite(c) ||
            !double.IsFinite(d) || !double.IsFinite(e) || !double.IsFinite(f))
            return false;

        transform = new TrackMapTransform(a, b, c, d, e, f);
        return true;
    }

    public bool TryProject(double worldX, double worldZ, out TrackCoordinate coordinate)
    {
        coordinate = default;
        if (!double.IsFinite(worldX) || !double.IsFinite(worldZ))
            return false;

        var x = _a * worldX + _b * worldZ + _c;
        var y = _d * worldX + _e * worldZ + _f;
        if (!double.IsFinite(x) || !double.IsFinite(y))
            return false;

        coordinate = new TrackCoordinate(x, y);
        return true;
    }
}

public static class TrackMapProjection
{
    /// <summary>Interpolates a normalized track-progress sample along the map centerline.</summary>
    public static bool TryProjectProgress(TrackDefinition track, double progress, out TrackCoordinate coordinate)
    {
        ArgumentNullException.ThrowIfNull(track);
        coordinate = default;

        if (!double.IsFinite(progress) || progress < 0 || progress > 1 ||
            track.Centerline is null || track.Centerline.Count < 2)
            return false;

        var scaled = progress * (track.Centerline.Count - 1);
        var index = (int)Math.Floor(scaled);
        if (index >= track.Centerline.Count - 1)
        {
            coordinate = track.Centerline[^1];
            return true;
        }

        var fraction = scaled - index;
        var start = track.Centerline[index];
        var end = track.Centerline[index + 1];
        coordinate = new TrackCoordinate(
            start.X + ((end.X - start.X) * fraction),
            start.Y + ((end.Y - start.Y) * fraction));
        return true;
    }
}
