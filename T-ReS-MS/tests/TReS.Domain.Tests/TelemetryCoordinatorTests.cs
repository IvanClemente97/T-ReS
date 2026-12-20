using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using TReS.Domain;
using TReS.Diagnostics;
using TReS.Telemetry;
using Xunit;

namespace TReS.Domain.Tests;

public sealed class TelemetryCoordinatorTests
{
    [Fact]
    public async Task Starts_polls_and_exposes_a_valid_latest_snapshot()
    {
        var timestamp = DateTimeOffset.UtcNow;
        var adapter = new FakeAdapter(CreateSnapshot(timestamp));
        await using var coordinator = new TelemetryCoordinator(
            new[] { adapter }, TimeSpan.FromMilliseconds(5), TimeSpan.FromSeconds(2));

        await coordinator.StartAsync();
        await adapter.ReadCalled.Task.WaitAsync(TimeSpan.FromSeconds(2));
        var snapshot = await WaitForSnapshotAsync(coordinator);

        Assert.Equal("Driver", Assert.Single(snapshot.Cars).Driver.DisplayName);
        Assert.Equal(AdapterConnectionState.Connected, Assert.Single(coordinator.GetAdapterStatuses()).State);
        var diagnostics = await WaitForDiagnosticsAsync(coordinator, adapter);
        Assert.True(diagnostics.PollCount > 0);
        Assert.True(diagnostics.SnapshotsPublished > 0);
        Assert.Equal(AdapterConnectionState.Connected, diagnostics.State);

        await coordinator.StopAsync();
        Assert.True(adapter.WasStopped);
    }

    [Fact]
    public async Task Reports_adapter_start_failure_without_stopping_other_adapters()
    {
        var broken = new FakeAdapter(CreateSnapshot(DateTimeOffset.UtcNow), failStart: true);
        var healthy = new FakeAdapter(CreateSnapshot(DateTimeOffset.UtcNow), simulatorId: "healthy");
        await using var coordinator = new TelemetryCoordinator(
            new[] { broken, healthy }, TimeSpan.FromMilliseconds(5), TimeSpan.FromSeconds(2));

        await coordinator.StartAsync();
        await healthy.ReadCalled.Task.WaitAsync(TimeSpan.FromSeconds(2));

        var statuses = coordinator.GetAdapterStatuses();
        Assert.Equal(AdapterConnectionState.Faulted, statuses.Single(status => status.SimulatorId == "test-sim").State);
        Assert.Equal(AdapterConnectionState.Connected, statuses.Single(status => status.SimulatorId == "healthy").State);
    }

    private static async Task<AdapterDiagnostics> WaitForDiagnosticsAsync(TelemetryCoordinator coordinator, ITelemetryAdapter adapter)
    {
        var collector = new TelemetryDiagnosticsCollector(coordinator, new[] { adapter });
        for (var attempt = 0; attempt < 100; attempt++)
        {
            var diagnostics = Assert.Single(collector.GetSnapshot());
            if (diagnostics.PollCount > 0 && diagnostics.SnapshotsPublished > 0)
                return diagnostics;
            await Task.Delay(10);
        }

        throw new TimeoutException("Coordinator did not record diagnostic metrics.");
    }

    private static async Task<SessionSnapshot> WaitForSnapshotAsync(TelemetryCoordinator coordinator)
    {
        for (var attempt = 0; attempt < 100; attempt++)
        {
            var snapshots = coordinator.GetLatestSnapshots();
            if (snapshots.Count > 0)
                return snapshots[0];
            await Task.Delay(10);
        }

        throw new TimeoutException("Coordinator did not publish the test snapshot.");
    }

    private static SessionSnapshot CreateSnapshot(DateTimeOffset timestamp) =>
        new("test-sim", "Test Track", null, timestamp, new[]
        {
            new CarTelemetry(
                new DriverIdentity("driver-1", "Driver", null, null, null, null),
                1, null, 0, null, null, null, null, null, null, null)
            {
                ParticipantId = "car-1"
            }
        });

    private sealed class FakeAdapter : ITelemetryAdapter
    {
        private readonly SessionSnapshot _snapshot;
        private readonly bool _failStart;
        private readonly string _simulatorId;

        public FakeAdapter(SessionSnapshot snapshot, bool failStart = false, string simulatorId = "test-sim")
        {
            _snapshot = snapshot with { SimulatorId = simulatorId };
            _failStart = failStart;
            _simulatorId = simulatorId;
        }

        public string SimulatorId => _simulatorId;
        public string DisplayName => _simulatorId;
        public AdapterConnectionState State { get; private set; } = AdapterConnectionState.Disconnected;
        public string? LastError => _failStart ? "Synthetic startup failure" : null;
        public TaskCompletionSource<bool> ReadCalled { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public bool WasStopped { get; private set; }

        public Task StartAsync(CancellationToken cancellationToken)
        {
            if (_failStart)
            {
                State = AdapterConnectionState.Faulted;
                throw new InvalidOperationException("Synthetic startup failure");
            }

            State = AdapterConnectionState.Connected;
            return Task.CompletedTask;
        }

        public ValueTask<SessionSnapshot?> ReadLatestAsync(CancellationToken cancellationToken)
        {
            ReadCalled.TrySetResult(true);
            return ValueTask.FromResult<SessionSnapshot?>(_snapshot);
        }

        public Task StopAsync(CancellationToken cancellationToken)
        {
            WasStopped = true;
            State = AdapterConnectionState.Disconnected;
            return Task.CompletedTask;
        }

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }
}
