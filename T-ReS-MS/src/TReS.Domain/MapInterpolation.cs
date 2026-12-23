using System;
using System.Collections.Generic;

namespace TReS.Domain;

/// <summary>
/// Smooths map markers between telemetry snapshots. Sources such as
/// LMU-Socket scoring or ACC broadcasting arrive well below display rate;
/// without this the 60 Hz render only teleports markers on each snapshot.
/// Interpolation is by participant identity (never list index, so an
/// overtake cannot cross two cars), linear between the last two exact
/// points, and it never extrapolates beyond the newest exact point.
/// Teleports / resets / long gaps snap instead of sweeping across the map.
/// </summary>
public sealed class MapMarkerInterpolator
{
    public readonly record struct Point(string Id, double X, double Y);

    private readonly Dictionary<string, (double X, double Y)> _displayed = new(StringComparer.Ordinal);
    private readonly Dictionary<string, (double X, double Y)> _from = new(StringComparer.Ordinal);
    private readonly Dictionary<string, (double X, double Y)> _to = new(StringComparer.Ordinal);
    private double _startSeconds;
    private double _durationSeconds;
    private double _lastIngestSeconds = double.NaN;
    private readonly List<string> _stale = new();

    /// <summary>Feed the newest exact marker positions (canvas or world coords).</summary>
    public void Ingest(IReadOnlyList<Point> points, double nowSeconds, bool snap = false)
    {
        ArgumentNullException.ThrowIfNull(points);
        var interval = double.IsNaN(_lastIngestSeconds)
            ? 0.05
            : nowSeconds - _lastIngestSeconds;
        _lastIngestSeconds = nowSeconds;
        _from.Clear();
        _to.Clear();
        foreach (var point in points)
        {
            _to[point.Id] = (point.X, point.Y);
            if (!snap && _displayed.TryGetValue(point.Id, out var shown))
            {
                var dx = point.X - shown.X;
                var dy = point.Y - shown.Y;
                // A jump this large in one interval is a reset/teleport/pit
                // spawn, not motion: snap rather than sweep across the map.
                if (dx * dx + dy * dy <= 220 * 220)
                    _from[point.Id] = shown;
                else
                    _from[point.Id] = (point.X, point.Y);
            }
            else
            {
                _from[point.Id] = (point.X, point.Y);
            }
        }
        // Drop identities that left the session (reused buffer: no
        // allocation per ingest at display rate).
        _stale.Clear();
        foreach (var id in _displayed.Keys)
            if (!_to.ContainsKey(id)) _stale.Add(id);
        foreach (var id in _stale) _displayed.Remove(id);

        _startSeconds = nowSeconds;
        _durationSeconds = snap || interval <= 0 || interval > 0.4
            ? 0
            : Math.Clamp(interval, 0.016, 0.25);
        Sample(nowSeconds);
    }

    /// <summary>Positions to draw at <paramref name="nowSeconds"/>; advances every render frame.</summary>
    public IReadOnlyDictionary<string, (double X, double Y)> Sample(double nowSeconds)
    {
        var fraction = _durationSeconds <= 0
            ? 1
            : Math.Clamp((nowSeconds - _startSeconds) / _durationSeconds, 0, 1);
        foreach (var (id, to) in _to)
        {
            var from = _from.TryGetValue(id, out var f) ? f : to;
            _displayed[id] = (
                from.X + (to.X - from.X) * fraction,
                from.Y + (to.Y - from.Y) * fraction);
        }
        return _displayed;
    }

    public void Reset()
    {
        _displayed.Clear(); _from.Clear(); _to.Clear();
        _durationSeconds = 0; _lastIngestSeconds = double.NaN;
    }
}
