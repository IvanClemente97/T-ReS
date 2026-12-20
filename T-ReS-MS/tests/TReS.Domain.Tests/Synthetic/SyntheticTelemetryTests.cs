using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using TReS.Domain;
using Xunit;

namespace TReS.Domain.Tests;

/// <summary>
/// End-to-end synthetic telemetry tests requested for T-ReS MS: every
/// simulator is impersonated on its real transport (F1/LMU/ACC over UDP on
/// distinct ports, AC1 through its JSON bridge file, EVO through named
/// shared memory) while the real adapters and coordinator receive, validate
/// and list the data. Continuity is measured on distinct snapshot
/// timestamps observed through the coordinator, i.e. what the UI would see.
/// </summary>
[Collection("SyntheticTelemetry")]
public sealed class SyntheticTelemetryTests
{
    private sealed class SimMetrics
    {
        public int DistinctSnapshots;
        public double MaxGapSeconds;
        public DateTimeOffset? LastTimestamp;
        public DateTimeOffset? LastObservedAt;
        public double MinProgress = double.MaxValue;
        public double MaxProgress = double.MinValue;
        public int MaxCars;
    }

    [Fact]
    public async Task Synthetic_continuity_all_simulators_stream_without_cuts_for_15_seconds()
    {
        await using var harness = SyntheticHarness.Create();
        await harness.StartAsync();

        var metrics = harness.SimulatorIds.ToDictionary(id => id, _ => new SimMetrics());
        var duration = TimeSpan.FromSeconds(15);
        var stopwatch = Stopwatch.StartNew();
        while (stopwatch.Elapsed < duration)
        {
            Observe(harness, metrics);
            await Task.Delay(25);
        }

        Observe(harness, metrics);

        // Minimum distinct snapshots in 15 s, well below feeder rates
        // (F1 20 Hz, LMU/ACC/EVO 10 Hz, AC1 5 Hz) to stay anti-flaky on a
        // shared CI runner, but high enough to prove constant listing.
        var minimums = new Dictionary<string, int>
        {
            ["f1"] = 100,
            ["lmu"] = 60,
            ["acc"] = 60,
            ["assetto_corsa_2014"] = 30,
            ["assetto_corsa_evo"] = 60
        };

        var lines = new List<string>
        {
            "### Synthetic telemetry continuity (15 s, all simulators concurrently)",
            "",
            "| Simulator | Distinct snapshots | Max gap between snapshots (s) | Cars listed |",
            "|---|---:|---:|---:|"
        };

        foreach (var simulatorId in harness.SimulatorIds)
        {
            var metric = metrics[simulatorId];
            lines.Add(
                $"| {simulatorId} | {metric.DistinctSnapshots} | {metric.MaxGapSeconds:F3} | {metric.MaxCars} |");

            Assert.True(
                metric.DistinctSnapshots >= minimums[simulatorId],
                $"{simulatorId}: only {metric.DistinctSnapshots} distinct snapshots in 15 s, " +
                $"expected at least {minimums[simulatorId]}.");
            Assert.True(
                metric.MaxGapSeconds < 1.0,
                $"{simulatorId}: max gap between distinct snapshots was {metric.MaxGapSeconds:F3} s.");
            Assert.Equal(4, metric.MaxCars);
            Assert.True(
                metric.MaxProgress - metric.MinProgress > 0.05,
                $"{simulatorId}: listed position/progress did not advance " +
                $"({metric.MinProgress:F3}..{metric.MaxProgress:F3}).");
        }

        // F1 must list both native deltas and Motion XY positions.
        var f1 = harness.Coordinator.GetLatestSnapshots()
            .Single(snapshot => snapshot.SimulatorId == "f1");
        var f1Leader = f1.Cars.Single(car => car.OverallPosition == 1);
        Assert.Null(f1Leader.IntervalGap);
        Assert.All(f1.Cars.Where(car => car.OverallPosition > 1), car =>
        {
            Assert.NotNull(car.LeaderGap);
            Assert.NotNull(car.IntervalGap);
            Assert.Equal(1.0, car.IntervalGap!.Value);
        });
        Assert.All(f1.Cars, car => Assert.NotNull(car.WorldPosition));

        foreach (var diagnostics in harness.Coordinator.GetPollDiagnostics())
        {
            Assert.True(
                diagnostics.InvalidSnapshots == 0,
                $"{diagnostics.SimulatorId}: {diagnostics.InvalidSnapshots} invalid snapshots during healthy feed.");
            Assert.True(diagnostics.SnapshotsPublished > 0,
                $"{diagnostics.SimulatorId}: coordinator published no snapshots.");
        }

        foreach (var adapter in harness.Adapters)
        {
            Assert.True(adapter.PacketsRejected == 0,
                $"{adapter.SimulatorId}: {adapter.PacketsRejected} packets rejected during healthy feed.");
            Assert.True(adapter.SamplesRejected == 0,
                $"{adapter.SimulatorId}: {adapter.SamplesRejected} samples rejected during healthy feed.");
            Assert.NotEqual(AdapterConnectionState.Faulted, adapter.State);
        }

        WriteStepSummary(lines);
    }

    [Fact]
    public async Task Synthetic_malfunction_garbage_silence_and_recovery_all_simulators()
    {
        await using var harness = SyntheticHarness.Create();
        await harness.StartAsync();

        // Phase 1: healthy data; every simulator must list 4 cars.
        await WaitForAllSimulatorsAsync(harness, TimeSpan.FromSeconds(10));
        var rejectedBefore = harness.Adapters.ToDictionary(
            adapter => adapter.SimulatorId,
            adapter => adapter.PacketsRejected + adapter.SamplesRejected);

        // Phase 2: malfunction data on every transport at once (random and
        // truncated datagrams, grid/colour overflow, foreign session UID,
        // NaN values, duplicate positions, non-object JSON, over-complete
        // grid, unreasonable ACC split count, rejected ACC registration,
        // corrupt/stale/wrong-protocol AC1 file, EVO activeCars=61 and
        // duplicate GUIDs). Nothing may crash or fault permanently.
        harness.SetMode(FeederMode.Garbage);
        await Task.Delay(TimeSpan.FromSeconds(2));

        // Phase 3: silence. Stale snapshots must stop being served as
        // current once they exceed the coordinator maximum age (2 s).
        harness.SetMode(FeederMode.Silent);
        await Task.Delay(TimeSpan.FromSeconds(3.5));
        var duringSilence = harness.Coordinator.GetLatestSnapshots();
        Assert.True(
            duringSilence.Count == 0,
            "Stale snapshots still served during silence: " +
            string.Join(", ", duringSilence.Select(snapshot => snapshot.SimulatorId)));

        // Phase 4: healthy data again; reception must recover on its own,
        // without restarting adapters or the coordinator.
        harness.SetMode(FeederMode.Good);
        await WaitForAllSimulatorsAsync(harness, TimeSpan.FromSeconds(10));

        foreach (var adapter in harness.Adapters)
        {
            var rejected = adapter.PacketsRejected + adapter.SamplesRejected;
            Assert.True(
                rejected > rejectedBefore[adapter.SimulatorId],
                $"{adapter.SimulatorId}: malfunction data was not counted as rejected " +
                $"({rejectedBefore[adapter.SimulatorId]} -> {rejected}).");
            Assert.NotEqual(AdapterConnectionState.Faulted, adapter.State);
        }

        var statuses = harness.Coordinator.GetAdapterStatuses();
        Assert.All(statuses, status =>
            Assert.NotEqual(AdapterConnectionState.Faulted, status.State));

        WriteStepSummary(new[]
        {
            "### Synthetic telemetry malfunction",
            "",
            "Garbage on every transport, then 3.5 s of silence (no stale snapshot served), " +
            "then healthy data: all simulators recovered without restart and counted rejections."
        });
    }

    private static void Observe(SyntheticHarness harness, Dictionary<string, SimMetrics> metrics)
    {
        var now = DateTimeOffset.UtcNow;
        foreach (var snapshot in harness.Coordinator.GetLatestSnapshots())
        {
            if (!metrics.TryGetValue(snapshot.SimulatorId, out var metric))
                continue;
            metric.MaxCars = Math.Max(metric.MaxCars, snapshot.Cars.Count);
            var progress = ProgressOf(snapshot);
            if (progress is not null)
            {
                metric.MinProgress = Math.Min(metric.MinProgress, progress.Value);
                metric.MaxProgress = Math.Max(metric.MaxProgress, progress.Value);
            }

            if (metric.LastTimestamp == snapshot.SourceTimestamp)
                continue;
            if (metric.LastObservedAt is not null)
            {
                metric.MaxGapSeconds = Math.Max(
                    metric.MaxGapSeconds,
                    (now - metric.LastObservedAt.Value).TotalSeconds);
            }

            metric.DistinctSnapshots++;
            metric.LastTimestamp = snapshot.SourceTimestamp;
            metric.LastObservedAt = now;
        }
    }

    private static double? ProgressOf(SessionSnapshot snapshot)
    {
        var car = snapshot.Cars.FirstOrDefault(candidate => candidate.IsPlayer)
            ?? snapshot.Cars.FirstOrDefault();
        if (car?.Position is null)
            return null;
        return car.Position.Progress ?? (car.Position.X is null ? null : car.Position.X.Value / 1000.0);
    }

    private static async Task WaitForAllSimulatorsAsync(SyntheticHarness harness, TimeSpan timeout)
    {
        var deadline = DateTimeOffset.UtcNow + timeout;
        while (DateTimeOffset.UtcNow < deadline)
        {
            var snapshots = harness.Coordinator.GetLatestSnapshots();
            if (harness.SimulatorIds.All(id =>
                    snapshots.Any(snapshot => snapshot.SimulatorId == id && snapshot.Cars.Count == 4)))
                return;
            await Task.Delay(50);
        }

        var present = harness.Coordinator.GetLatestSnapshots()
            .Select(snapshot => $"{snapshot.SimulatorId}({snapshot.Cars.Count})");
        throw new TimeoutException(
            "Not all simulators listed 4 cars. Present: " + string.Join(", ", present) +
            ". Statuses: " + string.Join(", ", harness.Coordinator.GetAdapterStatuses()
                .Select(status => $"{status.SimulatorId}={status.State}:{status.Detail}")));
    }

    private static void WriteStepSummary(IEnumerable<string> lines)
    {
        var summaryPath = Environment.GetEnvironmentVariable("GITHUB_STEP_SUMMARY");
        if (string.IsNullOrWhiteSpace(summaryPath))
            return;
        try
        {
            File.AppendAllLines(summaryPath, lines.Concat(new[] { string.Empty }));
        }
        catch (IOException)
        {
            // Metrics reporting must never fail the test.
        }
        catch (UnauthorizedAccessException)
        {
        }
    }
}
