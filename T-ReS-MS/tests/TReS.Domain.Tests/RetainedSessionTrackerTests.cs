using System;
using TReS.Domain;
using TReS.Telemetry;
using Xunit;

namespace TReS.Domain.Tests;

public sealed class RetainedSessionTrackerTests
{
    private static readonly DateTimeOffset T0 = new(2026, 12, 20, 14, 0, 0, TimeSpan.Zero);

    private static SessionSnapshot Snapshot(
        string sessionId = "2026:0001",
        string simulatorId = "f1",
        string trackName = "Melbourne",
        SessionPhase phase = SessionPhase.Race,
        DateTimeOffset? at = null) =>
        new(simulatorId, trackName, null, at ?? T0, Array.Empty<CarTelemetry>())
        {
            SessionId = sessionId,
            Phase = phase
        };

    [Fact]
    public void SilenceRetainsLastSnapshotForReview()
    {
        var tracker = new RetainedSessionTracker();
        var live = Snapshot();
        Assert.Equal(SessionRetentionState.Live, tracker.Observe(live, T0).State);

        // ESC / pause / game closed: nothing fresh arrives any more.
        var retained = tracker.Observe(null, T0.AddSeconds(30));

        Assert.Equal(SessionRetentionState.Retained, retained.State);
        Assert.Same(live, retained.Snapshot);
        Assert.Equal(TimeSpan.FromSeconds(30), retained.RetainedFor);
        Assert.False(retained.SessionChanged);
        Assert.True(tracker.HasData);
    }

    [Fact]
    public void WaitingWhenNothingEverArrived()
    {
        var tracker = new RetainedSessionTracker();
        var view = tracker.Observe(null, T0);
        Assert.Equal(SessionRetentionState.Waiting, view.State);
        Assert.Null(view.Snapshot);
    }

    [Fact]
    public void ResumingSameSessionDoesNotReset()
    {
        var tracker = new RetainedSessionTracker();
        tracker.Observe(Snapshot(), T0);
        tracker.Observe(null, T0.AddMinutes(2));

        var resumed = tracker.Observe(Snapshot(at: T0.AddMinutes(2)), T0.AddMinutes(2));

        Assert.Equal(SessionRetentionState.Live, resumed.State);
        Assert.False(resumed.SessionChanged);
    }

    [Fact]
    public void NewSessionResets()
    {
        var tracker = new RetainedSessionTracker();
        tracker.Observe(Snapshot(sessionId: "2026:0001"), T0);
        tracker.Observe(null, T0.AddMinutes(5));

        var next = Snapshot(sessionId: "2026:0002", at: T0.AddMinutes(6));
        var view = tracker.Observe(next, T0.AddMinutes(6));

        Assert.Equal(SessionRetentionState.Live, view.State);
        Assert.True(view.SessionChanged);
        Assert.Same(next, view.Snapshot);
    }

    [Fact]
    public void CloseRaceClearsAndSuppressesSameSessionWhileItStillSends()
    {
        var tracker = new RetainedSessionTracker();
        tracker.Observe(Snapshot(), T0);
        tracker.Observe(null, T0.AddSeconds(10));

        tracker.Close();
        Assert.False(tracker.HasData);
        Assert.Equal(SessionRetentionState.Waiting, tracker.Observe(null, T0.AddSeconds(11)).State);

        // Closing while the same session is still live stays blank...
        tracker.Observe(Snapshot(), T0.AddSeconds(12));
        tracker.Close();
        var suppressed = tracker.Observe(Snapshot(at: T0.AddSeconds(13)), T0.AddSeconds(13));
        Assert.Equal(SessionRetentionState.Waiting, suppressed.State);
        Assert.Null(suppressed.Snapshot);

        // ...until telemetry stops or a new session starts.
        tracker.Observe(null, T0.AddSeconds(20));
        var back = tracker.Observe(Snapshot(at: T0.AddSeconds(21)), T0.AddSeconds(21));
        Assert.Equal(SessionRetentionState.Live, back.State);
    }

    [Fact]
    public void WithoutSessionIdTrackOrPhaseChangeCountsAsNewSession()
    {
        var tracker = new RetainedSessionTracker();
        SessionSnapshot NoId(string track, SessionPhase phase) =>
            new("acc", track, null, T0, Array.Empty<CarTelemetry>()) { Phase = phase };

        tracker.Observe(NoId("Monza", SessionPhase.Qualifying), T0);
        var resumed = tracker.Observe(NoId("Monza", SessionPhase.Qualifying), T0.AddMinutes(1));
        Assert.False(resumed.SessionChanged);

        var race = tracker.Observe(NoId("Monza", SessionPhase.Race), T0.AddMinutes(2));
        Assert.True(race.SessionChanged);

        var otherTrack = tracker.Observe(NoId("Spa", SessionPhase.Race), T0.AddMinutes(3));
        Assert.True(otherTrack.SessionChanged);
    }
}
