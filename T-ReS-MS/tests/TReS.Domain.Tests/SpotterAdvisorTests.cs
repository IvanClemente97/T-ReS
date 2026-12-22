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
}
