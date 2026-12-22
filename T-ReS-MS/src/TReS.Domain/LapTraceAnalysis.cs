using System;
using System.Collections.Generic;
using System.Linq;

namespace TReS.Domain;

/// <summary>One recorded player sample (history trace, 20 Hz).</summary>
public sealed record LapTraceSample(
    double T, double? SpeedKmh, double? Throttle, double? Brake,
    double? Steering, int? Gear, bool? Drs, double? WorldX, double? WorldZ,
    double? LapProgress, int? Sector, int? LapNumber);

/// <summary>Trace segment belonging to one lap. LapNumber is the simulator's
/// when recorded; for older traces without it, segments are numbered by
/// order and <see cref="Inferred"/> is true — never presented as official.</summary>
public sealed record LapTraceSegment(
    int LapNumber, bool Inferred, IReadOnlyList<LapTraceSample> Samples)
{
    public double DurationSeconds => Samples.Count < 2 ? 0 : Samples[^1].T - Samples[0].T;
    public double? MaxSpeedKmh => Samples.Select(s => s.SpeedKmh).Max();
    public int GearChanges
    {
        get
        {
            var changes = 0; int? previous = null;
            foreach (var sample in Samples)
            {
                if (sample.Gear is not int gear) continue;
                if (previous is int before && gear != before) changes++;
                previous = gear;
            }
            return changes;
        }
    }
    public double? FullThrottlePercent => Percent(s => s.Throttle >= 0.98);
    public double? BrakingPercent => Percent(s => s.Brake > 0.05);
    private double? Percent(Func<LapTraceSample, bool> predicate)
    {
        var known = Samples.Where(s => s.Throttle is not null || s.Brake is not null).ToArray();
        return known.Length == 0 ? null : 100.0 * known.Count(predicate) / known.Length;
    }
}

public static class LapTraceAnalysis
{
    /// <summary>Split a recorded trace into laps. Uses the recorded lap
    /// number when present; otherwise a progress wrap (near 1 → near 0)
    /// starts a new inferred segment. Segments with &lt;10 samples or
    /// covering &lt;20% of the lap are dropped as fragments (pit/menu).</summary>
    public static IReadOnlyList<LapTraceSegment> SegmentLaps(IReadOnlyList<LapTraceSample> samples)
    {
        var segments = new List<List<LapTraceSample>>();
        var inferred = !samples.Any(s => s.LapNumber is > 0);
        List<LapTraceSample>? current = null;
        int? currentLap = null;
        LapTraceSample? previous = null;
        foreach (var sample in samples.OrderBy(s => s.T))
        {
            var newLap = current is null
                || (!inferred && sample.LapNumber is int lap && lap != currentLap)
                || (inferred && previous?.LapProgress is double before && sample.LapProgress is double now
                    && before > 0.8 && now < 0.2);
            if (newLap)
            {
                current = new List<LapTraceSample>();
                segments.Add(current);
                currentLap = sample.LapNumber;
            }
            current!.Add(sample);
            previous = sample;
        }

        var result = new List<LapTraceSegment>();
        var order = 0;
        foreach (var segment in segments)
        {
            order++;
            if (segment.Count < 10) continue;
            var progresses = segment.Where(s => s.LapProgress is not null)
                .Select(s => s.LapProgress!.Value).ToArray();
            if (progresses.Length > 0 && progresses.Max() - progresses.Min() < 0.2) continue;
            var number = !inferred && segment[0].LapNumber is int recorded ? recorded : order;
            result.Add(new LapTraceSegment(number, inferred, segment));
        }
        return result;
    }

    /// <summary>Elapsed seconds from segment start at a lap progress (0..1),
    /// linearly interpolated between recorded samples; null when the lap
    /// never reaches that progress — no invented times.</summary>
    public static double? ElapsedAtProgress(LapTraceSegment segment, double progress)
    {
        LapTraceSample? previous = null;
        foreach (var sample in segment.Samples)
        {
            if (sample.LapProgress is not double current) continue;
            if (current >= progress)
            {
                if (previous?.LapProgress is not double before || current <= before)
                    return sample.T - segment.Samples[0].T;
                var fraction = (progress - before) / (current - before);
                return previous.T + fraction * (sample.T - previous.T) - segment.Samples[0].T;
            }
            previous = sample;
        }
        return null;
    }

    /// <summary>Delta A−B in seconds at each progress step (positive = A
    /// slower there). Null where either lap lacks that progress.</summary>
    public static IReadOnlyList<double?> DeltaByProgress(
        LapTraceSegment a, LapTraceSegment b, int steps = 100)
    {
        var result = new double?[steps + 1];
        for (var i = 0; i <= steps; i++)
        {
            var progress = (double)i / steps;
            var ta = ElapsedAtProgress(a, progress);
            var tb = ElapsedAtProgress(b, progress);
            result[i] = ta is double x && tb is double y ? x - y : null;
        }
        return result;
    }

    /// <summary>Channel value nearest a lap progress, for chart resampling.</summary>
    public static double? ValueAtProgress(
        LapTraceSegment segment, double progress, Func<LapTraceSample, double?> channel)
    {
        LapTraceSample? best = null;
        var bestDistance = double.MaxValue;
        foreach (var sample in segment.Samples)
        {
            if (sample.LapProgress is not double current || channel(sample) is null) continue;
            var distance = Math.Abs(current - progress);
            if (distance < bestDistance) { bestDistance = distance; best = sample; }
        }
        return best is null || bestDistance > 0.02 ? null : channel(best);
    }

    /// <summary>Theoretical optimum: sum of the best recorded sector times
    /// (valid laps only when validity is known). Null if any sector missing.</summary>
    public static (int? OptimalMs, int? BestLapMs, int? BestLapNumber) OptimalAndBest(
        IEnumerable<(int LapNumber, int? LapMs, int? S1, int? S2, int? S3, bool? Valid)> laps)
    {
        var list = laps.Where(l => l.Valid != false).ToArray();
        var s1 = list.Select(l => l.S1).Where(v => v > 0).Min();
        var s2 = list.Select(l => l.S2).Where(v => v > 0).Min();
        var s3 = list.Select(l => l.S3).Where(v => v > 0).Min();
        var best = list.Where(l => l.LapMs > 0).OrderBy(l => l.LapMs).FirstOrDefault();
        return (s1 is int a && s2 is int b && s3 is int c ? a + b + c : null,
            best.LapMs, best.LapMs is null ? null : best.LapNumber);
    }
}
