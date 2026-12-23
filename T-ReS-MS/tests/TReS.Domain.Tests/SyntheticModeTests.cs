using TReS.Domain;
using TReS.Telemetry;
using Xunit;

namespace TReS.Domain.Tests;

/// <summary>
/// EPIC-5 / E5.5 + E5.7: integrated synthetic mode through the real
/// coordinator pipeline (validation, freshness, latest store), including
/// the limit scenarios: disconnect, corrupt data and staleness.
/// </summary>
public sealed class SyntheticModeTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 21, 10, 0, 0, TimeSpan.Zero);

    [Theory]
    [InlineData(SyntheticScenario.Race, SessionPhase.Race)]
    [InlineData(SyntheticScenario.Qualifying, SessionPhase.Qualifying)]
    [InlineData(SyntheticScenario.Practice, SessionPhase.Practice)]
    public void Generator_MarksSynthetic_AndIsDeterministic(SyntheticScenario scenario, SessionPhase phase)
    {
        var options = new SyntheticOptions("F1", scenario, Seed: 7);
        var a = SyntheticSnapshotGenerator.Generate(options, TimeSpan.FromSeconds(95), Now);
        var b = SyntheticSnapshotGenerator.Generate(options, TimeSpan.FromSeconds(95), Now);

        Assert.True(a.IsSynthetic);
        Assert.Equal("SYNTHETIC", a.SimulatorId);
        Assert.Equal(phase, a.Phase);
        Assert.Equal(20, a.Cars.Count);
        Assert.Single(a.Cars, car => car.IsPlayer);
        Assert.Equal(a.Cars[0].WorldX, b.Cars[0].WorldX);
        Assert.Empty(TelemetrySnapshotValidator.Validate(a, Now, TimeSpan.FromSeconds(2)));
    }

    [Fact]
    public async Task Adapter_IdleUntilStarted_ThenEmitsAndStops()
    {
        await using var adapter = new SyntheticTelemetryAdapter();
        Assert.Null(await adapter.ReadLatestAsync(default));

        adapter.StartScenario(new SyntheticOptions("ACC", SyntheticScenario.Race));
        var snapshot = await adapter.ReadLatestAsync(default);
        Assert.NotNull(snapshot);
        Assert.True(snapshot!.IsSynthetic);
        Assert.Contains("ACC", snapshot.TrackName);

        adapter.StopScenario();
        Assert.Null(await adapter.ReadLatestAsync(default));
        Assert.Equal(AdapterConnectionState.Disconnected, adapter.State);
    }

    [Fact]
    public async Task Coordinator_AcceptsSynthetic_AndRejectsCorruptWithoutLosingLastValid()
    {
        await using var adapter = new SyntheticTelemetryAdapter();
        adapter.StartScenario(new SyntheticOptions("F1", SyntheticScenario.CorruptData,
            Duration: TimeSpan.FromMinutes(1)));
        await using var coordinator = new TelemetryCoordinator(
            new[] { adapter }, TimeSpan.FromMilliseconds(5), TimeSpan.FromSeconds(2));
        await coordinator.StartAsync();
        await Task.Delay(250);

        var snapshots = coordinator.GetLatestSnapshots();
        Assert.Single(snapshots);
        Assert.True(snapshots[0].IsSynthetic);
        var diagnostics = Assert.Single(coordinator.GetPollDiagnostics());
        Assert.True(diagnostics.InvalidSnapshots > 0, "corrupt snapshots must be counted");
        Assert.True(diagnostics.SnapshotsPublished > 0, "valid snapshots must keep flowing");
        await coordinator.StopAsync();
    }

    [Fact]
    public async Task Coordinator_StaleSynthetic_NeverBecomesCurrent()
    {
        await using var adapter = new SyntheticTelemetryAdapter();
        adapter.StartScenario(new SyntheticOptions("F1", SyntheticScenario.StaleData,
            Duration: TimeSpan.FromMinutes(1)));
        await using var coordinator = new TelemetryCoordinator(
            new[] { adapter }, TimeSpan.FromMilliseconds(5), TimeSpan.FromSeconds(2));
        await coordinator.StartAsync();
        await Task.Delay(200);

        Assert.Empty(coordinator.GetLatestSnapshots());
        await coordinator.StopAsync();
    }

    [Fact]
    public async Task Adapter_DisconnectScenario_GoesSilentAfterFortyPercent()
    {
        await using var adapter = new SyntheticTelemetryAdapter();
        adapter.StartScenario(new SyntheticOptions("LMU", SyntheticScenario.Disconnect,
            Duration: TimeSpan.FromSeconds(10)));
        Assert.NotNull(await adapter.ReadLatestAsync(default));
        // Deterministic: restart with a start time already past 40% of the
        // duration instead of sleeping (CI timers are not reliable).
        adapter.StartScenario(new SyntheticOptions("LMU", SyntheticScenario.Disconnect,
            Duration: TimeSpan.FromSeconds(10)),
            DateTimeOffset.UtcNow - TimeSpan.FromSeconds(5));
        Assert.Null(await adapter.ReadLatestAsync(default));
        Assert.Equal(AdapterConnectionState.Disconnected, adapter.State);
        Assert.Contains("Desconexión", adapter.LastError);
    }
}
