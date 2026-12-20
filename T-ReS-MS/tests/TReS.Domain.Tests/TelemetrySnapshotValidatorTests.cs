using TReS.Domain;
using Xunit;

namespace TReS.Domain.Tests;

public sealed class TelemetrySnapshotValidatorTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 19, 12, 0, 0, TimeSpan.Zero);

    private static SessionSnapshot ValidSnapshot(params CarTelemetry[] cars) =>
        new("acc", "Spa-Francorchamps", "GP", Now, cars);

    private static CarTelemetry Car(string driverId, string participantId, int position = 1) =>
        new(new DriverIdentity(driverId, driverId, "GT3", "Porsche", "Team", "GT3"),
            position, position, 4, TimeSpan.FromMinutes(2), TimeSpan.FromMinutes(2), null,
            null, null, null, "#FFFFFF")
        { ParticipantId = participantId };

    [Fact]
    public void Accepts_valid_snapshot_with_typed_world_position_and_gap()
    {
        var car = Car("driver-1", "entry-1") with
        {
            Position = new(PositionKind.World3D, 10, 20, 30, null, DistanceUnit.Meter, "acc-world"),
            Gap = new(1.25, GapKind.TimeToLeader, GapUnit.Seconds)
        };

        var issues = TelemetrySnapshotValidator.Validate(ValidSnapshot(car), Now, TimeSpan.FromSeconds(2));

        Assert.Empty(issues);
    }

    [Fact]
    public void Rejects_stale_snapshot()
    {
        var snapshot = ValidSnapshot(Car("driver-1", "entry-1")) with { SourceTimestamp = Now.AddSeconds(-5) };

        Assert.Contains(TelemetrySnapshotValidator.Validate(snapshot, Now, TimeSpan.FromSeconds(2)),
            issue => issue.Code == "stale_snapshot");
    }

    [Fact]
    public void Rejects_future_snapshot()
    {
        var snapshot = ValidSnapshot(Car("driver-1", "entry-1")) with { SourceTimestamp = Now.AddMilliseconds(1) };

        Assert.Contains(TelemetrySnapshotValidator.Validate(snapshot, Now, TimeSpan.FromSeconds(2)),
            issue => issue.Code == "future_snapshot");
    }

    [Fact]
    public void Rejects_duplicate_participant_and_driver_ids()
    {
        var snapshot = ValidSnapshot(Car("driver-1", "entry-1", 1), Car("driver-1", "entry-2", 2));

        var issues = TelemetrySnapshotValidator.Validate(snapshot, Now, TimeSpan.FromSeconds(2));

        Assert.Contains(issues, issue => issue.Code == "duplicate_driver_id");
    }

    [Fact]
    public void Rejects_duplicate_participant_ids()
    {
        var snapshot = ValidSnapshot(Car("driver-1", "entry-1", 1), Car("driver-2", "entry-1", 2));

        Assert.Contains(TelemetrySnapshotValidator.Validate(snapshot, Now, TimeSpan.FromSeconds(2)),
            issue => issue.Code == "duplicate_participant_id");
    }

    [Fact]
    public void Rejects_duplicate_overall_positions()
    {
        var snapshot = ValidSnapshot(Car("driver-1", "entry-1", 1), Car("driver-2", "entry-2", 1));

        Assert.Contains(TelemetrySnapshotValidator.Validate(snapshot, Now, TimeSpan.FromSeconds(2)),
            issue => issue.Code == "duplicate_overall_position");
    }

    [Fact]
    public void Rejects_partial_legacy_world_coordinates()
    {
        var car = Car("driver-1", "entry-1") with { WorldX = 1, WorldY = 2 };

        Assert.Contains(TelemetrySnapshotValidator.Validate(ValidSnapshot(car), Now, TimeSpan.FromSeconds(2)),
            issue => issue.Code == "partial_legacy_coordinates");
    }

    [Fact]
    public void Rejects_progress_outside_normalized_range()
    {
        var car = Car("driver-1", "entry-1") with
        {
            Position = new(PositionKind.TrackProgress, null, null, null, 1.2, null, null)
        };

        Assert.Contains(TelemetrySnapshotValidator.Validate(ValidSnapshot(car), Now, TimeSpan.FromSeconds(2)),
            issue => issue.Code == "invalid_track_progress");
    }

    [Fact]
    public void Rejects_gap_unit_that_does_not_match_gap_semantics()
    {
        var car = Car("driver-1", "entry-1") with
        {
            Gap = new(25, GapKind.TimeToLeader, GapUnit.Meters)
        };

        Assert.Contains(TelemetrySnapshotValidator.Validate(ValidSnapshot(car), Now, TimeSpan.FromSeconds(2)),
            issue => issue.Code == "gap_unit_mismatch");
    }

    [Fact]
    public void Rejects_negative_laps_and_non_positive_lap_times()
    {
        var car = Car("driver-1", "entry-1") with
        {
            CompletedLaps = -1,
            LastLap = TimeSpan.Zero
        };

        var issues = TelemetrySnapshotValidator.Validate(ValidSnapshot(car), Now, TimeSpan.FromSeconds(2));

        Assert.Contains(issues, issue => issue.Code == "negative_completed_laps");
        Assert.Contains(issues, issue => issue.Code == "invalid_last_lap");
    }

    [Fact]
    public void Rejects_non_finite_world_coordinates()
    {
        var car = Car("driver-1", "entry-1") with { WorldX = double.NaN, WorldY = 2, WorldZ = 3 };

        Assert.Contains(TelemetrySnapshotValidator.Validate(ValidSnapshot(car), Now, TimeSpan.FromSeconds(2)),
            issue => issue.Code == "non_finite_legacy_coordinates");
    }
}
