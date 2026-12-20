using System;
using TReS.Domain;

namespace TReS.Telemetry;

/// <summary>What the dashboard should show for the current session.</summary>
public enum SessionRetentionState
{
    /// <summary>No session data: listening for a simulator.</summary>
    Waiting,

    /// <summary>Fresh telemetry is arriving.</summary>
    Live,

    /// <summary>
    /// Telemetry stopped (pause/ESC, session end, game closed) but the last
    /// complete snapshot is kept on screen for review until the user closes
    /// the race or a new session starts.
    /// </summary>
    Retained
}

/// <summary>Result of feeding the tracker one observation.</summary>
public sealed record RetainedSessionView(
    SessionSnapshot? Snapshot,
    SessionRetentionState State,
    TimeSpan RetainedFor,
    bool SessionChanged);

/// <summary>
/// Session lifecycle for the dashboard: freeze the last valid snapshot when
/// telemetry stops instead of blanking the screen, resume seamlessly when the
/// same session comes back, reset when a new session starts, and clear on
/// demand ("Cerrar carrera").
///
/// Session identity: simulator + SessionId when the source provides one
/// (F1 sessionUID). Sources without a session id fall back to
/// simulator + track + layout + phase, so moving from qualifying to the race
/// (or changing circuit) counts as a new session, while pausing and resuming
/// the same session never resets. A flashback/restart inside the same F1
/// session keeps the same sessionUID, so it does not reset either.
/// </summary>
public sealed class RetainedSessionTracker
{
    private SessionSnapshot? _lastSnapshot;
    private string? _lastIdentityKey;
    private DateTimeOffset _lastFreshAtUtc;
    private string? _closedIdentityKey;

    public bool HasData => _lastSnapshot is not null;

    /// <summary>
    /// Feed the freshest snapshot (null when nothing fresh is arriving, e.g.
    /// the coordinator's freshness window expired) and get what to display.
    /// </summary>
    public RetainedSessionView Observe(SessionSnapshot? fresh, DateTimeOffset nowUtc)
    {
        if (fresh is null)
        {
            // Telemetry stopped: any "closed" suppression lifts, because the
            // next data to arrive belongs to whatever session starts next.
            _closedIdentityKey = null;
            return _lastSnapshot is null
                ? new RetainedSessionView(null, SessionRetentionState.Waiting, TimeSpan.Zero, false)
                : new RetainedSessionView(
                    _lastSnapshot,
                    SessionRetentionState.Retained,
                    nowUtc > _lastFreshAtUtc ? nowUtc - _lastFreshAtUtc : TimeSpan.Zero,
                    false);
        }

        var identityKey = BuildIdentityKey(fresh);

        // The user closed this exact session while it was still sending:
        // stay blank until a different session arrives or telemetry stops.
        if (_closedIdentityKey is not null &&
            string.Equals(_closedIdentityKey, identityKey, StringComparison.Ordinal))
        {
            return new RetainedSessionView(null, SessionRetentionState.Waiting, TimeSpan.Zero, false);
        }

        var sessionChanged = _lastIdentityKey is not null &&
            !string.Equals(_lastIdentityKey, identityKey, StringComparison.Ordinal);
        _closedIdentityKey = null;
        _lastSnapshot = fresh;
        _lastIdentityKey = identityKey;
        _lastFreshAtUtc = nowUtc;
        return new RetainedSessionView(fresh, SessionRetentionState.Live, TimeSpan.Zero, sessionChanged);
    }

    /// <summary>
    /// "Cerrar carrera": drop the retained/live session and go back to
    /// waiting. If that same session is still sending telemetry it stays
    /// suppressed until it ends or a new session starts.
    /// </summary>
    public void Close()
    {
        _closedIdentityKey = _lastIdentityKey;
        _lastSnapshot = null;
        _lastIdentityKey = null;
    }

    public static string BuildIdentityKey(SessionSnapshot snapshot)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        if (!string.IsNullOrWhiteSpace(snapshot.SessionId))
            return $"{snapshot.SimulatorId}|session:{snapshot.SessionId}";

        var track = !string.IsNullOrWhiteSpace(snapshot.TrackId)
            ? snapshot.TrackId
            : snapshot.TrackName ?? string.Empty;
        return $"{snapshot.SimulatorId}|track:{track}|layout:{snapshot.TrackLayout ?? string.Empty}|phase:{snapshot.Phase}";
    }
}
