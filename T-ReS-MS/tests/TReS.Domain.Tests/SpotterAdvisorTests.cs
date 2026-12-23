using System;
using System.Collections.Generic;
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

    private static SessionSnapshot At(DateTimeOffset at, params CarTelemetry[] cars) =>
        new("lmu", "Fuji", null, at, cars) { Phase = SessionPhase.Race };

    [Fact]
    public void GapTrendSaysClosingWithLiveValuesNotAFixedPhrase()
    {
        var tracker = new SpotterTrendTracker();
        var t0 = DateTimeOffset.UnixEpoch;
        IReadOnlyList<SpotterAdvice> advice = Array.Empty<SpotterAdvice>();
        // Gap ahead shrinks 2.40 -> 1.60 over 40 s; lap reference 80 s,
        // so the live rate is 1.6 s per lap, catch in about one lap.
        for (var i = 0; i <= 10; i++)
        {
            var gap = 2.4 - 0.08 * i;
            var player = Car("IVAN", 2, player: true) with
            {
                IntervalGap = new GapMeasurement(gap, GapKind.TimeToCarAhead, GapUnit.Seconds),
                ParticipantId = "ivan"
            };
            var ahead = Car("RIVAL", 1) with { ParticipantId = "rival" };
            advice = tracker.Observe(At(t0.AddSeconds(i * 4), ahead, player) with
            {
                PlayerLapHistory = new[]
                {
                    TimeSpan.FromSeconds(80), TimeSpan.FromSeconds(80.2),
                    TimeSpan.FromSeconds(79.9)
                }
            });
        }
        var trend = Assert.Single(advice, a => a.Kind == "tendencia-delante");
        Assert.Contains("1,60 s", trend.Text);
        Assert.Contains("1,6 s por vuelta", trend.Text);
        Assert.True(trend.Text.Contains("recortando") || trend.Text.Contains("Recortas") ||
                    trend.Text.Contains("le comes"));
        Assert.Contains("estimación", trend.Text);
        Assert.Equal(2, trend.Priority);
    }

    [Fact]
    public void GapTrendBehindGrowingSaysLeavingHimBehind()
    {
        var tracker = new SpotterTrendTracker();
        var t0 = DateTimeOffset.UnixEpoch;
        IReadOnlyList<SpotterAdvice> advice = Array.Empty<SpotterAdvice>();
        for (var i = 0; i <= 10; i++)
        {
            var gap = 0.8 + 0.05 * i; // 0.80 -> 1.30 over 40 s
            var player = Car("IVAN", 1, player: true) with { ParticipantId = "ivan" };
            var behind = Car("RIVAL", 2) with
            {
                ParticipantId = "rival",
                IntervalGap = new GapMeasurement(gap, GapKind.TimeToCarAhead, GapUnit.Seconds)
            };
            advice = tracker.Observe(At(t0.AddSeconds(i * 4), player, behind) with
            {
                PlayerLapHistory = new[]
                {
                    TimeSpan.FromSeconds(80), TimeSpan.FromSeconds(80.1),
                    TimeSpan.FromSeconds(80.0)
                }
            });
        }
        var trend = Assert.Single(advice, a => a.Kind == "tendencia-detras");
        Assert.Contains("1,30 s", trend.Text);
        Assert.True(trend.Text.Contains("dejando atrás") || trend.Text.Contains("alejas") ||
                    trend.Text.Contains("colchón"));
    }

    [Fact]
    public void SectorLossNamesSectorAndObservedProgressZone()
    {
        var tracker = new SpotterTrendTracker();
        var t0 = DateTimeOffset.UnixEpoch;
        CarTelemetry Player(int sector, double progress, int completed) =>
            Car("IVAN", 2, player: true) with
            {
                ParticipantId = "ivan",
                CurrentSector = sector,
                LapProgress = progress,
                CompletedLaps = completed,
                BestSector1Time = TimeSpan.FromSeconds(27.0),
                BestSector2Time = TimeSpan.FromSeconds(25.0),
                BestSector3Time = TimeSpan.FromSeconds(28.0)
            };
        tracker.Observe(At(t0, Player(1, 0.34, 4)));
        tracker.Observe(At(t0.AddSeconds(2), Player(2, 0.35, 4))); // S2 starts 35%
        tracker.Observe(At(t0.AddSeconds(30), Player(2, 0.69, 4)));
        tracker.Observe(At(t0.AddSeconds(32), Player(3, 0.70, 4))); // S3 starts 70%
        var finished = Player(1, 0.01, 5);
        var advice = tracker.Observe(At(t0.AddSeconds(60), finished) with
        {
            LapHistoryByParticipant = new Dictionary<string, IReadOnlyList<LapRecord>>
            {
                ["ivan"] = new[]
                {
                    new LapRecord(5, TimeSpan.FromSeconds(80.42),
                        TimeSpan.FromSeconds(27.05), TimeSpan.FromSeconds(25.42),
                        TimeSpan.FromSeconds(27.95), true, null)
                }
            }
        });
        var sector = Assert.Single(advice, a => a.Kind == "sector-zona");
        Assert.Contains("sector 2", sector.Text);
        Assert.Contains("35 %", sector.Text);
        Assert.Contains("70 %", sector.Text);
        Assert.Contains("0,42 s", sector.Text);
    }

    [Fact]
    public void PaceFuelAndTyreTrendsUseMeasuredRates()
    {
        var tracker = new SpotterTrendTracker();
        var t0 = DateTimeOffset.UnixEpoch;
        IReadOnlyList<SpotterAdvice> advice = Array.Empty<SpotterAdvice>();
        // Two laps: fuel 30 -> 24 L (3 L/lap), worst wear 40 -> 46 %
        // (3 %/lap), pace degrading against the previous stint.
        for (var i = 0; i <= 8; i++)
        {
            var distance = i * 0.25; // laps
            var player = Car("IVAN", 2, player: true) with
            {
                ParticipantId = "ivan",
                CompletedLaps = 10 + (int)distance,
                LapProgress = distance - (int)distance,
                FuelLiters = 30 - 3 * distance,
                TyreWearPercent = new[] { 40 + 3 * distance, 38.0, 35.0, 34.0 }
            };
            advice = tracker.Observe(At(t0.AddSeconds(i * 20), player) with
            {
                TotalLaps = 25,
                PlayerLapHistory = new[]
                {
                    TimeSpan.FromSeconds(80), TimeSpan.FromSeconds(80.1),
                    TimeSpan.FromSeconds(80.0), TimeSpan.FromSeconds(80.2),
                    TimeSpan.FromSeconds(80.1), TimeSpan.FromSeconds(81.0),
                    TimeSpan.FromSeconds(81.2), TimeSpan.FromSeconds(81.1)
                }
            });
        }
        Assert.Contains(advice, a => a.Kind == "ritmo" && a.Text.Contains("más lento"));
        Assert.Contains(advice, a => a.Kind == "combustible-tendencia" &&
                                     a.Text.Contains("3,00 L por vuelta") &&
                                     a.Text.Contains("estimación"));
        Assert.Contains(advice, a => a.Kind == "desgaste" &&
                                     a.Text.Contains("delantera izquierda") &&
                                     a.Text.Contains("3,0 % por vuelta"));
    }

    [Fact]
    public void ParallelPhraseCarriesVariableDistanceAndMovement()
    {
        var tracker = new SpotterProximityTracker();
        var t0 = DateTimeOffset.UnixEpoch;
        tracker.Observe(At(t0, CarAt("IVAN", 2, 0, 0, player: true)));
        tracker.Observe(At(t0.AddSeconds(1),
            CarAt("IVAN", 2, 0, -20, player: true),
            CarAt("RIVAL", 1, 3.4, -23, vehicleClass: "Hyper")));
        var passing = tracker.Observe(At(t0.AddSeconds(2),
            CarAt("IVAN", 2, 0, -40, player: true),
            CarAt("RIVAL", 1, 3.4, -41, vehicleClass: "Hyper")));
        var parallel = Assert.Single(passing,
            a => a.Kind.StartsWith("paralelo-derecha"));
        Assert.Contains("3,4 m de lado", parallel.Text);
        // The rival is still 1 m ahead and that lead is shrinking
        // (longitudinal +3 m -> +1 m), so the player is closing on
        // them; "Te está pasando" would describe the opposite motion.
        Assert.Contains("Le estás recortando", parallel.Text);

        // A rival coming from behind to alongside is the passing case.
        var overtaking = new SpotterProximityTracker();
        overtaking.Observe(At(t0, CarAt("IVAN", 2, 0, 0, player: true)));
        overtaking.Observe(At(t0.AddSeconds(1),
            CarAt("IVAN", 2, 0, -20, player: true),
            CarAt("RIVAL", 1, 3.4, -17, vehicleClass: "Hyper")));
        var overtaken = overtaking.Observe(At(t0.AddSeconds(2),
            CarAt("IVAN", 2, 0, -40, player: true),
            CarAt("RIVAL", 1, 3.4, -41, vehicleClass: "Hyper")));
        var passingAdvice = Assert.Single(overtaken,
            a => a.Kind.StartsWith("paralelo-derecha"));
        Assert.Contains("Te está pasando", passingAdvice.Text);
    }
}
