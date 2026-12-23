using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;
using TReS.TrackData;

namespace TReS.App;

/// <summary>
/// THE map style of T-ReS MS — one renderer for TIMING, MAPA, the engineer
/// mini-map, the header outline and HISTORIAL, so every circuit looks the
/// same everywhere (Ivan: «deberían de ser todos iguales, al de MAPA»).
/// Same background, blueprint grid, glow + cyan outline, uniform scale and
/// margin; only the canvas size changes.
/// </summary>
public static class TrackMapStyle
{
    public const double Margin = 30;
    public static readonly Brush Background = Frozen(4, 11, 20);
    public static readonly Brush GridLine = Frozen(16, 42, 68);
    public static readonly Brush Glow = Frozen(14, 74, 110);
    public static readonly Brush Line = Frozen(45, 212, 255);
    public static readonly Brush Player = Frozen(45, 212, 255);
    public static readonly Brush Leader = Frozen(245, 181, 68);
    public static readonly Brush Rival = Frozen(157, 180, 204);

    private static Brush Frozen(byte r, byte g, byte b)
    {
        var brush = new SolidColorBrush(Color.FromRgb(r, g, b));
        brush.Freeze();
        return brush;
    }

    public static bool TryViewport(
        IReadOnlyList<TrackCoordinate> points, double width, double height,
        out MapViewportTransform viewport, double margin = Margin)
    {
        viewport = default;
        // Same uniform scale everywhere; only the margin shrinks on the
        // small engineer mini-map so the circuit is not squeezed by a
        // margin sized for the full MAPA panel.
        var effectiveMargin = Math.Min(margin, Math.Min(width, height) * 0.06);
        return points.Count >= 2 && MapViewportTransform.TryCreate(
            points.Min(p => p.X), points.Max(p => p.X),
            points.Min(p => p.Y), points.Max(p => p.Y),
            width, height, effectiveMargin, out viewport);
    }

    public static Point ToCanvas(MapViewportTransform viewport, TrackCoordinate point)
    {
        var mapped = viewport.ToViewport(point);
        return new Point(mapped.X, mapped.Y);
    }

    /// <summary>Blueprint grid, identical to the MAPA panel.</summary>
    public static void AddGrid(Canvas canvas, double width, double height)
    {
        for (var x = 44d; x < width; x += 44)
            canvas.Children.Add(new Line
            {
                X1 = x, X2 = x, Y1 = 0, Y2 = height,
                Stroke = GridLine, StrokeThickness = 1, IsHitTestVisible = false
            });
        for (var y = 44d; y < height; y += 44)
            canvas.Children.Add(new Line
            {
                X1 = 0, X2 = width, Y1 = y, Y2 = y,
                Stroke = GridLine, StrokeThickness = 1, IsHitTestVisible = false
            });
    }

    /// <summary>Glow + cyan outline, closed loop, exactly as in MAPA.</summary>
    public static void AddOutline(
        Canvas canvas, MapViewportTransform viewport,
        IReadOnlyList<TrackCoordinate> points, bool closed = true, double lineThickness = 4)
    {
        if (points.Count < 2)
            return;
        var linePoints = new PointCollection(points.Select(p => ToCanvas(viewport, p)));
        if (closed && !points[^1].Equals(points[0]))
            linePoints.Add(ToCanvas(viewport, points[0]));
        canvas.Children.Add(new Polyline
        {
            Stroke = Glow, StrokeThickness = lineThickness * 2.5,
            StrokeLineJoin = PenLineJoin.Round, Points = linePoints,
            IsHitTestVisible = false
        });
        canvas.Children.Add(new Polyline
        {
            Stroke = Line, StrokeThickness = lineThickness,
            StrokeLineJoin = PenLineJoin.Round, Points = linePoints,
            IsHitTestVisible = false
        });
    }
}
