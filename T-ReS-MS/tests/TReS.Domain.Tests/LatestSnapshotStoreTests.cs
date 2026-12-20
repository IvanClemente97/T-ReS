using TReS.Domain;
using TReS.Telemetry;
using Xunit;

namespace TReS.Domain.Tests;

public sealed class LatestSnapshotStoreTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 19, 12, 0, 0, TimeSpan.Zero);

    private static SessionSnapshot Snapshot(string simulator, DateTimeOffset timestamp, string driverId = "driver-1") =>
        new(simulator, "Spa", "GP", timestamp,
            new[]
            {
                new CarTelemetry(
                    new DriverIdentity(driverId, driverId, "GT3", "Porsche", "Team", "GT3"),
                    1, 1, 3, TimeSpan.FromMinutes(2), TimeSpan.FromMinutes(2), null,
                    null, null, null, "#FFFFFF")
                { ParticipantId = "entry-1" }
            });

    [Fact]
    public void Publishes_and_reads_latest_fresh_snapshot()
    {
        var store = new LatestSnapshotStore();
        var sample = Snapshot("acc", Now);

        var result = store.Publish(sample, Now, TimeSpan.FromSeconds(2));

        Assert.Equal(SnapshotPublishStatus.Accepted, result.Status);
        Assert.True(store.TryGetLatest("ACC", Now, TimeSpan.FromSeconds(2), out var latest));
        Assert.Same(sample, latest);
    }

    [Fact]
    public void Does_not_replace_newer_snapshot_with_out_of_order_sample()
    {
        var store = new LatestSnapshotStore();
        var newer = Snapshot("acc", Now);
        store.Publish(newer, Now, TimeSpan.FromSeconds(2));

        var result = store.Publish(Snapshot("acc", Now.AddMilliseconds(-100)), Now, TimeSpan.FromSeconds(2));

        Assert.Equal(SnapshotPublishStatus.OutOfOrder, result.Status);
        Assert.True(store.TryGetLatest("acc", Now, TimeSpan.FromSeconds(2), out var latest));
        Assert.Same(newer, latest);
    }

    [Fact]
    public void Rejects_stale_sample_without_publishing()
    {
        var store = new LatestSnapshotStore();

        var result = store.Publish(Snapshot("acc", Now.AddSeconds(-5)), Now, TimeSpan.FromSeconds(2));

        Assert.Equal(SnapshotPublishStatus.Invalid, result.Status);
        Assert.False(store.TryGetLatest("acc", Now, TimeSpan.FromSeconds(2), out _));
    }

    [Fact]
    public void Invalid_sample_does_not_replace_last_valid_sample()
    {
        var store = new LatestSnapshotStore();
        var valid = Snapshot("acc", Now.AddMilliseconds(-10));
        store.Publish(valid, Now, TimeSpan.FromSeconds(2));
        var invalid = Snapshot("acc", Now) with
        {
            Cars = new[]
            {
                new CarTelemetry(
                    new DriverIdentity("driver-2", "Driver 2", null, null, null, null),
                    0, null, 0, null, null, null, null, null, null, null)
            }
        };

        var result = store.Publish(invalid, Now, TimeSpan.FromSeconds(2));

        Assert.Equal(SnapshotPublishStatus.Invalid, result.Status);
        Assert.True(store.TryGetLatest("acc", Now, TimeSpan.FromSeconds(2), out var latest));
        Assert.Same(valid, latest);
    }

    [Fact]
    public void Read_fails_when_cached_snapshot_expires()
    {
        var store = new LatestSnapshotStore();
        store.Publish(Snapshot("acc", Now), Now, TimeSpan.FromSeconds(2));

        Assert.False(store.TryGetLatest("acc", Now.AddSeconds(3), TimeSpan.FromSeconds(2), out _));
    }

    [Fact]
    public void Clear_can_remove_one_simulator_or_all()
    {
        var store = new LatestSnapshotStore();
        store.Publish(Snapshot("acc", Now), Now, TimeSpan.FromSeconds(2));
        store.Publish(Snapshot("lmu", Now), Now, TimeSpan.FromSeconds(2));

        store.Clear("acc");

        Assert.False(store.TryGetLatest("acc", Now, TimeSpan.FromSeconds(2), out _));
        Assert.True(store.TryGetLatest("lmu", Now, TimeSpan.FromSeconds(2), out _));

        store.Clear();

        Assert.False(store.TryGetLatest("lmu", Now, TimeSpan.FromSeconds(2), out _));
    }
}
