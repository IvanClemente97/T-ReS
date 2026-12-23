using System;
using System.Collections.Generic;
using TReS.Domain;
using Xunit;

namespace TReS.Domain.Tests;

/// <summary>
/// Regression for the 10-15 fps map on LMU native: data arrives at poll
/// rate (~60 Hz) and the UI must advance interpolation BEFORE ingesting
/// each new snapshot. Ingesting first reset the segment at fraction 0
/// every frame, so markers only moved on the poll/display beat.
/// </summary>
public sealed class MapPerformanceTests
{
    private static List<MapMarkerInterpolator.Point> Grid(double offset)
    {
        var points = new List<MapMarkerInterpolator.Point>(37);
        for (var i = 0; i < 37; i++)
            points.Add(new MapMarkerInterpolator.Point($"car{i}", offset + i * 10, i * 5));
        return points;
    }

    [Fact]
    public void Markers_move_every_frame_when_data_arrives_at_display_rate()
    {
        var interpolator = new MapMarkerInterpolator();
        var previous = double.NegativeInfinity;
        var moves = 0;
        for (var frame = 0; frame < 120; frame++)
        {
            var now = frame / 60.0;
            // UI order after the fix: advance, then ingest newest exact.
            // Before the first snapshot there is no marker to sample:
            // Sample correctly returns an empty set instead of inventing
            // a car, so the first frame has nothing to compare.
            if (interpolator.Sample(now).TryGetValue("car0", out var marker))
            {
                if (frame > 2 && marker.X > previous + 0.01)
                    moves++;
                previous = marker.X;
            }
            interpolator.Ingest(Grid(frame * 2.0), now);
        }
        Assert.True(moves >= 110, $"markers moved on {moves}/117 frames");
    }

    [Fact]
    public void Markers_glide_between_slow_snapshots()
    {
        var interpolator = new MapMarkerInterpolator();
        interpolator.Ingest(Grid(0), 0);
        interpolator.Ingest(Grid(100), 0.1); // 10 Hz source
        var last = 0.0;
        for (var frame = 1; frame <= 6; frame++)
        {
            var x = interpolator.Sample(0.1 + frame / 60.0)["car0"].X;
            Assert.True(x > last, $"frame {frame}: {x} <= {last}");
            last = x;
        }
        Assert.Equal(100, interpolator.Sample(1)["car0"].X, 1);
    }

    [Fact]
    public void Sample_at_display_rate_allocates_almost_nothing()
    {
        var interpolator = new MapMarkerInterpolator();
        interpolator.Ingest(Grid(0), 0);
        interpolator.Ingest(Grid(50), 0.05);
        for (var i = 0; i < 60; i++)
            interpolator.Sample(i / 60.0);
        var before = GC.GetAllocatedBytesForCurrentThread();
        for (var i = 0; i < 3600; i++)
            interpolator.Sample(1 + i / 60.0);
        var allocated = GC.GetAllocatedBytesForCurrentThread() - before;
        Assert.True(allocated < 4096, $"Sample allocated {allocated} bytes over 3600 frames");
    }
}
