using System;
using System.Collections.Generic;
using TReS.Domain;

namespace TReS.Telemetry;

public enum SnapshotPublishStatus
{
    Accepted,
    Invalid,
    OutOfOrder
}

public sealed record SnapshotPublishResult(
    SnapshotPublishStatus Status,
    IReadOnlyList<TelemetryValidationIssue> Issues);

/// <summary>
/// Thread-safe latest-snapshot cache. Invalid or out-of-order samples never replace the last accepted snapshot.
/// </summary>
public sealed class LatestSnapshotStore
{
    private readonly object _sync = new();
    private readonly Dictionary<string, SessionSnapshot> _latest = new(StringComparer.OrdinalIgnoreCase);

    public SnapshotPublishResult Publish(
        SessionSnapshot snapshot,
        DateTimeOffset now,
        TimeSpan maximumAge)
    {
        var issues = TelemetrySnapshotValidator.Validate(snapshot, now, maximumAge);
        if (issues.Count > 0)
            return new(SnapshotPublishStatus.Invalid, issues);

        lock (_sync)
        {
            if (_latest.TryGetValue(snapshot.SimulatorId, out var current) &&
                snapshot.SourceTimestamp <= current.SourceTimestamp)
            {
                return new(
                    SnapshotPublishStatus.OutOfOrder,
                    new[]
                    {
                        new TelemetryValidationIssue(
                            "out_of_order_snapshot",
                            "Snapshot timestamp must be newer than the last accepted sample.")
                    });
            }

            _latest[snapshot.SimulatorId] = snapshot;
        }

        return new(SnapshotPublishStatus.Accepted, Array.Empty<TelemetryValidationIssue>());
    }

    public bool TryGetLatest(
        string simulatorId,
        DateTimeOffset now,
        TimeSpan maximumAge,
        out SessionSnapshot? snapshot)
    {
        snapshot = null;
        if (string.IsNullOrWhiteSpace(simulatorId) || maximumAge < TimeSpan.Zero)
            return false;

        lock (_sync)
        {
            if (!_latest.TryGetValue(simulatorId, out var current))
                return false;

            if (!TelemetryFreshness.IsFresh(current.SourceTimestamp, now, maximumAge))
                return false;

            snapshot = current;
            return true;
        }
    }

    public void Clear(string? simulatorId = null)
    {
        lock (_sync)
        {
            if (string.IsNullOrWhiteSpace(simulatorId))
                _latest.Clear();
            else
                _latest.Remove(simulatorId);
        }
    }
}
