using System;
using System.Collections.Generic;

namespace TReS.TrackData;

public enum WorldCoordinateAxis
{
    X,
    Y,
    Z
}

/// <summary>A calibration point linking three-dimensional simulator coordinates to a track-map coordinate.</summary>
public sealed record WorldMapAnchor(double WorldX, double WorldY, double WorldZ, TrackCoordinate MapCoordinate);

/// <summary>Three non-collinear anchors define an affine transform for one simulator/track/layout.</summary>
public sealed record TrackMapCalibration(
    string SimulatorId,
    string TrackId,
    string? Layout,
    IReadOnlyList<WorldMapAnchor> Anchors,
    WorldCoordinateAxis HorizontalAxisA = WorldCoordinateAxis.X,
    WorldCoordinateAxis HorizontalAxisB = WorldCoordinateAxis.Z);

public sealed class TrackMapTransform
{
    private readonly double _a;
    private readonly double _b;
    private readonly double _c;
    private readonly double _d;
    private readonly double _e;
    private readonly double _f;
    private readonly WorldCoordinateAxis _axisA;
    private readonly WorldCoordinateAxis _axisB;

    private TrackMapTransform(double a, double b, double c, double d, double e, double f, WorldCoordinateAxis axisA, WorldCoordinateAxis axisB)
    {
        _a = a;
        _b = b;
        _c = c;
        _d = d;
        _e = e;
        _f = f;
        _axisA = axisA;
        _axisB = axisB;
    }

    public static bool TryCreate(TrackMapCalibration calibration, out TrackMapTransform? transform)
    {
        ArgumentNullException.ThrowIfNull(calibration);
        transform = null;

        if (string.IsNullOrWhiteSpace(calibration.SimulatorId) ||
            string.IsNullOrWhiteSpace(calibration.TrackId) ||
            calibration.Anchors is null ||
            calibration.Anchors.Count != 3 ||
            calibration.HorizontalAxisA == calibration.HorizontalAxisB)
            return false;

        var p1 = calibration.Anchors[0];
        var p2 = calibration.Anchors[1];
        var p3 = calibration.Anchors[2];

        if (!IsFinite(p1) || !IsFinite(p2) || !IsFinite(p3))
            return false;

        var x1 = GetAxis(p1, calibration.HorizontalAxisA);
        var x2 = GetAxis(p2, calibration.HorizontalAxisA);
        var x3 = GetAxis(p3, calibration.HorizontalAxisA);
        var z1 = GetAxis(p1, calibration.HorizontalAxisB);
        var z2 = GetAxis(p2, calibration.HorizontalAxisB);
        var z3 = GetAxis(p3, calibration.HorizontalAxisB);

        var determinant =
            x1 * (z2 - z3) +
            x2 * (z3 - z1) +
            x3 * (z1 - z2);

        if (!double.IsFinite(determinant) || Math.Abs(determinant) < 1e-10)
            return false;

        var a = (p1.MapCoordinate.X * (z2 - z3) +
                 p2.MapCoordinate.X * (z3 - z1) +
                 p3.MapCoordinate.X * (z1 - z2)) / determinant;
        var b = (x1 * (p2.MapCoordinate.X - p3.MapCoordinate.X) +
                 x2 * (p3.MapCoordinate.X - p1.MapCoordinate.X) +
                 x3 * (p1.MapCoordinate.X - p2.MapCoordinate.X)) / determinant;
        var c = (p1.MapCoordinate.X * (x2 * z3 - x3 * z2) +
                 p2.MapCoordinate.X * (x3 * z1 - x1 * z3) +
                 p3.MapCoordinate.X * (x1 * z2 - x2 * z1)) / determinant;

        var d = (p1.MapCoordinate.Y * (z2 - z3) +
                 p2.MapCoordinate.Y * (z3 - z1) +
                 p3.MapCoordinate.Y * (z1 - z2)) / determinant;
        var e = (x1 * (p2.MapCoordinate.Y - p3.MapCoordinate.Y) +
                 x2 * (p3.MapCoordinate.Y - p1.MapCoordinate.Y) +
                 x3 * (p1.MapCoordinate.Y - p2.MapCoordinate.Y)) / determinant;
        var f = (p1.MapCoordinate.Y * (x2 * z3 - x3 * z2) +
                 p2.MapCoordinate.Y * (x3 * z1 - x1 * z3) +
                 p3.MapCoordinate.Y * (x1 * z2 - x2 * z1)) / determinant;

        if (!double.IsFinite(a) || !double.IsFinite(b) || !double.IsFinite(c) ||
            !double.IsFinite(d) || !double.IsFinite(e) || !double.IsFinite(f))
            return false;

        transform = new TrackMapTransform(a, b, c, d, e, f, calibration.HorizontalAxisA, calibration.HorizontalAxisB);
        return true;
    }

    public bool TryProject(double worldX, double worldY, double worldZ, out TrackCoordinate coordinate)
    {
        coordinate = default;
        if (!double.IsFinite(worldX) || !double.IsFinite(worldY) || !double.IsFinite(worldZ))
            return false;

        var axisA = GetAxis(worldX, worldY, worldZ, _axisA);
        var axisB = GetAxis(worldX, worldY, worldZ, _axisB);
        var x = _a * axisA + _b * axisB + _c;
        var y = _d * axisA + _e * axisB + _f;
        if (!double.IsFinite(x) || !double.IsFinite(y))
            return false;

        coordinate = new TrackCoordinate(x, y);
        return true;
    }

    private static double GetAxis(WorldMapAnchor anchor, WorldCoordinateAxis axis) => GetAxis(anchor.WorldX, anchor.WorldY, anchor.WorldZ, axis);

    private static double GetAxis(double worldX, double worldY, double worldZ, WorldCoordinateAxis axis) => axis switch
    {
        WorldCoordinateAxis.X => worldX,
        WorldCoordinateAxis.Y => worldY,
        WorldCoordinateAxis.Z => worldZ,
        _ => double.NaN
    };

    private static bool IsFinite(WorldMapAnchor anchor) =>
        double.IsFinite(anchor.WorldX) &&
        double.IsFinite(anchor.WorldY) &&
        double.IsFinite(anchor.WorldZ) &&
        double.IsFinite(anchor.MapCoordinate.X) &&
        double.IsFinite(anchor.MapCoordinate.Y);
}

public static class TrackMapProjection
{
    /// <summary>
    /// Whether a coordinate can belong to this circuit: inside the
    /// centerline bounds expanded by a generous margin (pit lane, run-off).
    /// Paused/menu telemetry can report every car at the world origin,
    /// far outside the circuit; drawing those exact XY values stacks all
    /// markers in a canvas corner, so callers fall back to lap-progress
    /// projection (labelled approximate) instead.
    /// </summary>
    public static bool IsPlausibleOnTrack(
        IReadOnlyList<TrackCoordinate> centerline, TrackCoordinate coordinate)
    {
        if (centerline is null || centerline.Count < 2 ||
            !double.IsFinite(coordinate.X) || !double.IsFinite(coordinate.Y))
            return false;
        double minX = double.MaxValue, maxX = double.MinValue;
        double minY = double.MaxValue, maxY = double.MinValue;
        foreach (var point in centerline)
        {
            minX = Math.Min(minX, point.X); maxX = Math.Max(maxX, point.X);
            minY = Math.Min(minY, point.Y); maxY = Math.Max(maxY, point.Y);
        }
        var marginX = Math.Max(300, (maxX - minX) * 0.2);
        var marginY = Math.Max(300, (maxY - minY) * 0.2);
        return coordinate.X >= minX - marginX && coordinate.X <= maxX + marginX &&
               coordinate.Y >= minY - marginY && coordinate.Y <= maxY + marginY;
    }

    /// <summary>
    /// Interpolates a normalized lap-progress sample along the centerline by arc length.
    /// The centerline is a closed loop: the last point connects back to the first, so
    /// progress 0 and 1 are the same point. Repeating the first point at the end is
    /// accepted and treated as the same loop.
    /// </summary>
    public static bool TryProjectProgress(TrackDefinition track, double progress, out TrackCoordinate coordinate)
    {
        ArgumentNullException.ThrowIfNull(track);
        coordinate = default;

        if (!double.IsFinite(progress) || progress < 0 || progress > 1 ||
            track.Centerline is null)
            return false;

        var points = track.Centerline;
        var count = points.Count;
        if (count >= 2 && points[^1].Equals(points[0]))
            count--;

        if (count < 3)
            return false;

        var totalLength = 0d;
        for (var index = 0; index < count; index++)
        {
            var point = points[index];
            if (!double.IsFinite(point.X) || !double.IsFinite(point.Y))
                return false;

            totalLength += SegmentLength(point, points[(index + 1) % count]);
        }

        if (!double.IsFinite(totalLength) || totalLength <= 0)
            return false;

        if (progress >= 1)
        {
            coordinate = points[0];
            return true;
        }

        var target = progress * totalLength;
        var accumulated = 0d;
        for (var index = 0; index < count; index++)
        {
            var start = points[index];
            var end = points[(index + 1) % count];
            var length = SegmentLength(start, end);
            if (length <= 0)
                continue;

            if (target <= accumulated + length)
            {
                var fraction = (target - accumulated) / length;
                coordinate = new TrackCoordinate(
                    start.X + ((end.X - start.X) * fraction),
                    start.Y + ((end.Y - start.Y) * fraction));
                return true;
            }

            accumulated += length;
        }

        coordinate = points[0];
        return true;
    }

    private static double SegmentLength(TrackCoordinate start, TrackCoordinate end)
    {
        var dx = end.X - start.X;
        var dy = end.Y - start.Y;
        return Math.Sqrt((dx * dx) + (dy * dy));
    }
}


/// <summary>
/// Fits track coordinates into a viewport with ONE uniform scale for both
/// axes, centred, flipping Y for screen coordinates. Stretching each axis
/// independently to fill the panel would deform the circuit proportions
/// (a wide circuit drawn tall and thin), so the limiting axis decides the
/// scale and the other axis simply leaves empty space.
/// </summary>
public readonly record struct MapViewportTransform(double Scale, double OffsetX, double OffsetY, double MinX, double MinY, double ViewportHeight)
{
    public static bool TryCreate(
        double minX, double maxX, double minY, double maxY,
        double viewportWidth, double viewportHeight, double margin,
        out MapViewportTransform transform)
    {
        transform = default;
        if (!double.IsFinite(minX) || !double.IsFinite(maxX) ||
            !double.IsFinite(minY) || !double.IsFinite(maxY) ||
            viewportWidth <= 2 * margin || viewportHeight <= 2 * margin)
            return false;

        var rangeX = Math.Max(1, maxX - minX);
        var rangeY = Math.Max(1, maxY - minY);
        var scale = Math.Min(
            (viewportWidth - 2 * margin) / rangeX,
            (viewportHeight - 2 * margin) / rangeY);
        transform = new MapViewportTransform(
            scale,
            (viewportWidth - rangeX * scale) / 2,
            (viewportHeight - rangeY * scale) / 2,
            minX, minY, viewportHeight);
        return true;
    }

    public TrackCoordinate ToViewport(TrackCoordinate point) => new(
        OffsetX + (point.X - MinX) * Scale,
        ViewportHeight - OffsetY - (point.Y - MinY) * Scale);
}
