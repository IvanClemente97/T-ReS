using System.Collections.Generic;
using TReS.Domain;
using Xunit;

namespace TReS.Domain.Tests;

public sealed class LapTraceAnalysisTests
{
    private static List<LapTraceSample> Lap(double t0, double duration, int? lapNumber, double speed)
    {
        var samples = new List<LapTraceSample>();
        for (var i = 0; i <= 100; i++)
        {
            var progress = i / 100.0;
            samples.Add(new LapTraceSample(
                t0 + duration * progress, speed, progress < 0.5 ? 1 : 0.2,
                progress is > 0.5 and < 0.6 ? 0.9 : 0, 0.1,
                1 + i / 20, progress > 0.8, progress * 1000, progress * 500,
                progress, progress < 0.34 ? 1 : progress < 0.67 ? 2 : 3, lapNumber));
        }
        return samples;
    }

    [Fact]
    public void Segments_by_recorded_lap_number_and_counts_gear_changes()
    {
        var samples = Lap(0, 90, 4, 280);
        samples.AddRange(Lap(90, 88, 5, 290));
        var segments = LapTraceAnalysis.SegmentLaps(samples);
        Assert.Equal(2, segments.Count);
        Assert.Equal(4, segments[0].LapNumber);
        Assert.False(segments[0].Inferred);
        Assert.Equal(5, segments[0].GearChanges);
        Assert.Equal(290, segments[1].MaxSpeedKmh);
    }

    [Fact]
    public void Old_traces_without_lap_number_segment_by_progress_wrap_as_inferred()
    {
        var samples = Lap(0, 90, null, 280);
        samples.AddRange(Lap(90, 88, null, 290));
        var segments = LapTraceAnalysis.SegmentLaps(samples);
        Assert.Equal(2, segments.Count);
        Assert.True(segments[0].Inferred);
    }

    [Fact]
    public void Delta_by_progress_shows_where_time_is_lost()
    {
        var a = LapTraceAnalysis.SegmentLaps(Lap(0, 90, 1, 280))[0];
        var b = LapTraceAnalysis.SegmentLaps(Lap(0, 88, 2, 290))[0];
        var delta = LapTraceAnalysis.DeltaByProgress(a, b);
        Assert.Equal(0, delta[0]!.Value, 3);
        Assert.Equal(1.0, delta[50]!.Value, 3);
        Assert.Equal(2.0, delta[100]!.Value, 3);
    }

    [Fact]
    public void Missing_progress_is_null_not_invented()
    {
        var partial = Lap(0, 45, 1, 280).GetRange(0, 51); // progress 0..0.5
        var segment = LapTraceAnalysis.SegmentLaps(partial)[0];
        Assert.Null(LapTraceAnalysis.ElapsedAtProgress(segment, 0.9));
        Assert.Null(LapTraceAnalysis.ValueAtProgress(segment, 0.9, s => s.Throttle));
    }

    [Fact]
    public void Optimal_is_sum_of_best_valid_sectors()
    {
        var (optimal, best, bestLap) = LapTraceAnalysis.OptimalAndBest(new[]
        {
            (1, (int?)90000, (int?)30000, (int?)30000, (int?)30000, (bool?)true),
            (2, (int?)89000, (int?)29500, (int?)30200, (int?)29300, (bool?)true),
            (3, (int?)80000, (int?)20000, (int?)20000, (int?)20000, (bool?)false),
        });
        Assert.Equal(29500 + 30000 + 29300, optimal);
        Assert.Equal(89000, best);
        Assert.Equal(2, bestLap);
    }
}
