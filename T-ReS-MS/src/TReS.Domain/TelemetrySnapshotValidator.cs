using System;
using System.Collections.Generic;

namespace TReS.Domain;

public sealed record TelemetryValidationIssue(string Code, string Message, string? ParticipantId = null);

public static class TelemetrySnapshotValidator
{
    public static IReadOnlyList<TelemetryValidationIssue> Validate(
        SessionSnapshot snapshot,
        DateTimeOffset now,
        TimeSpan maximumAge)
    {
        ArgumentNullException.ThrowIfNull(snapshot);

        var issues = new List<TelemetryValidationIssue>();

        if (maximumAge < TimeSpan.Zero)
            issues.Add(new("invalid_maximum_age", "Maximum sample age cannot be negative."));

        if (string.IsNullOrWhiteSpace(snapshot.SimulatorId))
            issues.Add(new("missing_simulator_id", "SimulatorId is required."));

        if (snapshot.SourceTimestamp > now)
            issues.Add(new("future_snapshot", "Snapshot source timestamp is in the future."));
        else if (maximumAge >= TimeSpan.Zero && now - snapshot.SourceTimestamp > maximumAge)
            issues.Add(new("stale_snapshot", "Snapshot is older than the configured maximum age."));

        if (snapshot.Cars is null)
        {
            issues.Add(new("missing_cars", "Cars collection cannot be null."));
            return issues;
        }

        var participantIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var driverIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var overallPositions = new HashSet<int>();

        foreach (var car in snapshot.Cars)
        {
            if (car is null)
            {
                issues.Add(new("null_car", "Cars collection contains a null entry."));
                continue;
            }

            var participantId = car.ParticipantId;
            if (!string.IsNullOrWhiteSpace(participantId) && !participantIds.Add(participantId))
                issues.Add(new("duplicate_participant_id", $"ParticipantId '{participantId}' occurs more than once.", participantId));

            if (car.Driver is null || string.IsNullOrWhiteSpace(car.Driver.DriverId))
                issues.Add(new("missing_driver_id", "Driver identity and DriverId are required.", participantId));
            else if (!driverIds.Add(car.Driver.DriverId))
                issues.Add(new("duplicate_driver_id", $"DriverId '{car.Driver.DriverId}' occurs more than once.", participantId));

            if (car.OverallPosition is <= 0)
                issues.Add(new("invalid_overall_position", "Overall position must be greater than zero when present.", participantId));
            else if (car.OverallPosition is int overall && !overallPositions.Add(overall))
                issues.Add(new("duplicate_overall_position", $"Overall position {overall} occurs more than once.", participantId));

            if (car.ClassPosition is <= 0)
                issues.Add(new("invalid_class_position", "Class position must be greater than zero when present.", participantId));

            if (car.CompletedLaps is < 0)
                issues.Add(new("negative_completed_laps", "Completed laps cannot be negative.", participantId));

            if (car.LastLap is { } lastLap && lastLap <= TimeSpan.Zero)
                issues.Add(new("invalid_last_lap", "Last lap must be a positive duration.", participantId));

            if (car.BestLap is { } bestLap && bestLap <= TimeSpan.Zero)
                issues.Add(new("invalid_best_lap", "Best lap must be a positive duration.", participantId));

            ValidateLegacyCoordinates(car, issues);
            ValidatePosition(car.Position, participantId, issues);
            if (car.WorldPosition is not null &&
                car.WorldPosition.Kind is not (PositionKind.World3D or PositionKind.TrackLocal2D))
                issues.Add(new("invalid_world_position_kind",
                    "WorldPosition must be World3D or TrackLocal2D.", participantId));
            ValidatePosition(car.WorldPosition, participantId, issues);
            if (car.LapProgress is double progress &&
                (!double.IsFinite(progress) || progress < 0 || progress > 1))
                issues.Add(new("invalid_lap_progress",
                    "LapProgress must be a finite value between 0 and 1.", participantId));
            ValidateGap(car.Gap, participantId, issues);
            ValidateGapSlot(car.LeaderGap, participantId, issues, leader: true);
            ValidateGapSlot(car.IntervalGap, participantId, issues, leader: false);
        }

        return issues;
    }

    private static void ValidateLegacyCoordinates(
        CarTelemetry car,
        ICollection<TelemetryValidationIssue> issues)
    {
        var count = (car.WorldX.HasValue ? 1 : 0) + (car.WorldY.HasValue ? 1 : 0) + (car.WorldZ.HasValue ? 1 : 0);
        if (count is > 0 and < 3)
            issues.Add(new("partial_legacy_coordinates", "Legacy WorldX, WorldY and WorldZ must be supplied together.", car.ParticipantId));

        if ((car.WorldX is double x && !double.IsFinite(x)) ||
            (car.WorldY is double y && !double.IsFinite(y)) ||
            (car.WorldZ is double z && !double.IsFinite(z)))
            issues.Add(new("non_finite_legacy_coordinates", "Legacy world coordinates must be finite numbers.", car.ParticipantId));
    }

    private static void ValidatePosition(
        TelemetryPosition? position,
        string? participantId,
        ICollection<TelemetryValidationIssue> issues)
    {
        if (position is null)
            return;

        var finite = IsFinite(position.X) && IsFinite(position.Y) && IsFinite(position.Z) && IsFinite(position.Progress);
        if (!finite)
        {
            issues.Add(new("non_finite_position", "Position values must be finite when supplied.", participantId));
            return;
        }

        switch (position.Kind)
        {
            case PositionKind.World3D:
                if (!position.X.HasValue || !position.Y.HasValue || !position.Z.HasValue ||
                    position.Progress.HasValue || !position.Unit.HasValue)
                    issues.Add(new("invalid_world_position", "World3D requires X/Y/Z and a distance unit; Progress must be absent.", participantId));
                break;
            case PositionKind.TrackLocal2D:
                if (!position.X.HasValue || !position.Y.HasValue || position.Z.HasValue ||
                    position.Progress.HasValue || !position.Unit.HasValue)
                    issues.Add(new("invalid_track_local_position", "TrackLocal2D requires X/Y and a distance unit; Z and Progress must be absent.", participantId));
                break;
            case PositionKind.TrackProgress:
                if (!position.Progress.HasValue || position.Progress is < 0 or > 1 ||
                    position.X.HasValue || position.Y.HasValue || position.Z.HasValue || position.Unit.HasValue)
                    issues.Add(new("invalid_track_progress", "TrackProgress requires only a normalized Progress value between 0 and 1.", participantId));
                break;
            default:
                issues.Add(new("unknown_position_kind", "Position kind is not supported.", participantId));
                break;
        }
    }

    private static void ValidateGap(
        GapMeasurement? gap,
        string? participantId,
        ICollection<TelemetryValidationIssue> issues)
    {
        if (gap is null)
            return;

        if (!double.IsFinite(gap.Value) || gap.Value < 0)
        {
            issues.Add(new("invalid_gap_value", "Gap must be a finite, non-negative value.", participantId));
            return;
        }

        var compatible = gap.Kind switch
        {
            GapKind.TimeToLeader or GapKind.TimeToCarAhead => gap.Unit == GapUnit.Seconds,
            GapKind.DistanceToLeader or GapKind.DistanceToCarAhead => gap.Unit is GapUnit.Meters or GapUnit.Kilometers,
            GapKind.LapsToLeader => gap.Unit == GapUnit.Laps,
            GapKind.ProgressToLeader => gap.Unit == GapUnit.TrackProgress,
            _ => false
        };

        if (!compatible)
            issues.Add(new("gap_unit_mismatch", $"Unit {gap.Unit} is incompatible with gap kind {gap.Kind}.", participantId));
    }

    private static void ValidateGapSlot(
        GapMeasurement? gap,
        string? participantId,
        ICollection<TelemetryValidationIssue> issues,
        bool leader)
    {
        if (gap is null)
            return;

        ValidateGap(gap, participantId, issues);
        var kindMatches = leader
            ? gap.Kind is GapKind.TimeToLeader or GapKind.DistanceToLeader or
                GapKind.LapsToLeader or GapKind.ProgressToLeader
            : gap.Kind is GapKind.TimeToCarAhead or GapKind.DistanceToCarAhead;
        if (!kindMatches)
            issues.Add(new("gap_slot_kind_mismatch",
                leader
                    ? "LeaderGap must describe a gap to the leader."
                    : "IntervalGap must describe a gap to the car ahead.",
                participantId));
    }

    private static bool IsFinite(double? value) => !value.HasValue || double.IsFinite(value.Value);
}
