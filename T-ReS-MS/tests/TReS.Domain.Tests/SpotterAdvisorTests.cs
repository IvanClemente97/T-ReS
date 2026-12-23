using System;
using System.Linq;
using TReS.Domain;
using TReS.Telemetry;
using Xunit;

namespace TReS.Domain.Tests;

/// <summary>Synthetic spotter rules; real-session voice is Ivan's check.</summary>
public sealed class SpotterAdvisorTests
{
    private static CarTelemetry Car(string name, int pos, bool player = false) =>
        new(new DriverIdentity(name, name, null, null, null, null),
            pos, null, 5, TimeSpan.FromSeconds(82), TimeSpan.FromSeconds(81),
            null, null, null, null, null) { IsPlayer = player };

    [Fact]
    public void FuelTrafficAndSectorLossAreReported()
    {
        var ahead = Car("AHEAD", 1);
        var player = Car("IVAN", 2, player: true) with
        {
            FuelRemainingLaps = 1.5,
            IntervalGap = new GapMeasurement(0.6, GapKind.TimeToCarAhead, GapUnit.Seconds),
            Sector1Time = TimeSpan.FromSeconds(28.0),
            BestSector1Time = TimeSpan.FromSeconds(27.2),
            Sector2Time = TimeSpan.FromSeconds(25.9),
            BestSector2Time = TimeSpan.FromSeconds(25.9)
        };
        var behind = Car("BEHIND", 3) with
        {
            IntervalGap = new GapMeasurement(0.4, GapKind.TimeToCarAhead, GapUnit.Seconds)
        };
        var snapshot = new SessionSnapshot("f1", "Melbourne", null,
            DateTimeOffset.UtcNow, new[] { ahead, player, behind });
        var advice = SpotterAdvisor.Advise(snapshot);
        Assert.Contains(advice, a => a.Kind == "combustible" && a.Priority == 3);
        Assert.Contains(advice, a => a.Kind == "detras" && a.Text.Contains("defiende"));
        Assert.Contains(advice, a => a.Kind == "mejora" && a.Text.Contains("S1"));
    }

    [Fact]
    public void MissingDataIsDashNeverInvented()
    {
        var snapshot = new SessionSnapshot("lmu", "Spa", null,
            DateTimeOffset.UtcNow, new[] { Car("IVAN", 1, player: true) });
        var advice = SpotterAdvisor.Advise(snapshot);
        Assert.Contains(advice, a => a.Kind == "combustible" && a.Text.Contains("—"));
        Assert.Contains(advice, a => a.Kind == "mejora" && a.Text.Contains("—"));
    }

    private static CarTelemetry CarAt(string name, int pos, double x, double z,
        bool player = false, string? vehicleClass = null) =>
        new(new DriverIdentity(name, name, null, null, null, vehicleClass),
            pos, null, 5, TimeSpan.FromSeconds(82), TimeSpan.FromSeconds(81),
            null, x, null, z, null)
        { IsPlayer = player, ParticipantId = name };

    private static SessionSnapshot Snapshot(params CarTelemetry[] cars) =>
        new("lmu", "Fuji", null, DateTimeOffset.UtcNow, cars)
        { Phase = SessionPhase.Race };

    [Fact]
    public void ParallelCarRightThenLeftThenClear()
    {
        var tracker = new SpotterProximityTracker();
        // Player drives towards -Z (north): right hand is +X.
        tracker.Observe(Snapshot(CarAt("IVAN", 2, 0, 0, player: true)));
        var right = tracker.Observe(Snapshot(
            CarAt("IVAN", 2, 0, -20, player: true),
            CarAt("RIVAL", 1, 3, -21, vehicleClass: "Hyper")));
        Assert.Contains(right, a => a.Kind.StartsWith("paralelo-derecha") &&
                                    a.Text.Contains("paralelo a tu derecha") &&
                                    a.Priority == 3);
        // Rival drops back: side clears exactly once.
        var clear = tracker.Observe(Snapshot(
            CarAt("IVAN", 2, 0, -40, player: true),
            CarAt("RIVAL", 1, 3, -21, vehicleClass: "Hyper")));
        Assert.Contains(clear, a => a.Kind == "libre-derecha");
        var left = tracker.Observe(Snapshot(
            CarAt("IVAN", 2, 0, -60, player: true),
            CarAt("RIVAL", 1, -3, -61, vehicleClass: "Hyper")));
        Assert.Contains(left, a => a.Kind.StartsWith("paralelo-izquierda") &&
                                   a.Text.Contains("paralelo a tu izquierda"));
    }

    [Fact]
    public void NoHeadingOrNoCoordinatesMeansNoInventedSide()
    {
        var tracker = new SpotterProximityTracker();
        // First observation only: no movement yet, no side invented.
        var first = tracker.Observe(Snapshot(
            CarAt("IVAN", 2, 0, 0, player: true),
            CarAt("RIVAL", 1, 3, -1)));
        Assert.DoesNotContain(first, a => a.Kind.StartsWith("paralelo"));
        var noCoords = tracker.Observe(Snapshot(Car("IVAN", 1, player: true)));
        Assert.Empty(noCoords);
    }

    [Fact]
    public void TrackActionAdviceCoversFlagLapsTyresAndPosition()
    {
        var player = CarAt("IVAN", 7, 0, 0, player: true, vehicleClass: "GTE") with
        {
            ClassPosition = 3,
            TyreCompound = "Medio",
            TyreAgeLaps = 12,
            CompletedLaps = 20
        };
        var snapshot = Snapshot(player) with
        {
            FlagLabel = "Bandera amarilla",
            TotalLaps = 30
        };
        var advice = SpotterAdvisor.Advise(snapshot);
        Assert.Contains(advice, a => a.Kind == "bandera" && a.Priority == 3);
        Assert.Contains(advice, a => a.Kind == "sesion" && a.Text.Contains("10 vueltas"));
        Assert.Contains(advice, a => a.Kind == "neumaticos" && a.Text.Contains("Medio"));
        Assert.Contains(advice, a => a.Kind == "posicion" && a.Text.Contains("GTE P3"));
    }
}
