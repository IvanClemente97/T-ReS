using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using TReS.Domain;

namespace TReS.Telemetry;

public sealed record SpotterAdvice(string Kind, string Text, int Priority);

/// <summary>
/// Dynamic spotter/engineer advice from real snapshot data only. Missing
/// data yields an explicit "—" line, never an invented number. Pure and
/// deterministic so synthetic tests can pin every rule.
/// </summary>
public static class SpotterAdvisor
{
    public static IReadOnlyList<SpotterAdvice> Advise(SessionSnapshot? snapshot)
    {
        var advice = new List<SpotterAdvice>();
        var player = snapshot?.Cars.FirstOrDefault(c => c.IsPlayer);
        if (snapshot is null || player is null)
        {
            advice.Add(new("estado", "Spotter: sin datos del jugador (—).", 0));
            return advice;
        }
        // Fuel
        if (player.FuelRemainingLaps is double laps && double.IsFinite(laps))
            advice.Add(new("combustible",
                laps < 2 ? $"Combustible bajo: {F(laps)} vueltas. Boxes ya."
                : laps < 5 ? $"Combustible: {F(laps)} vueltas, planifica parada."
                : $"Combustible OK: {F(laps)} vueltas.", laps < 2 ? 3 : laps < 5 ? 2 : 0));
        else if (player.FuelLiters is double liters && double.IsFinite(liters))
            advice.Add(new("combustible", $"Combustible en depósito: {F(liters)} L (vueltas restantes —).", liters < 5 ? 2 : 0));
        else if (player.VirtualEnergyPercent is double energy && double.IsFinite(energy))
            advice.Add(new("combustible", $"Energía virtual: {F(energy)} % (combustible —).", energy < 10 ? 2 : 0));
        else if (player.FuelInTankKg is double kg && double.IsFinite(kg))
            advice.Add(new("combustible", $"Combustible en depósito: {F(kg)} kg (vueltas restantes —).", kg < 5 ? 2 : 0));
        else
            advice.Add(new("combustible", "Combustible: — (el simulador no lo da).", 0));
        // Cars around: interval ahead + car behind by leader-gap difference,
        // falling back to world distance when gaps are absent.
        var ordered = snapshot.Cars.Where(c => c.OverallPosition is not null)
            .OrderBy(c => c.OverallPosition).ToList();
        var idx = ordered.FindIndex(c => c.IsPlayer);
        if (idx > 0)
        {
            var ahead = ordered[idx - 1];
            var gap = player.IntervalGap?.Value;
            advice.Add(new("delante", gap is double g && double.IsFinite(g)
                ? $"Delante: {ahead.Driver.DisplayName} a {F(g)} s."
                : $"Delante: {ahead.Driver.DisplayName} (gap —).", gap is < 1.0 ? 2 : 0));
        }
        if (idx >= 0 && idx < ordered.Count - 1)
        {
            var behind = ordered[idx + 1];
            double? gap = behind.IntervalGap?.Value;
            if (gap is null && behind.LeaderGap is not null && player.LeaderGap is not null)
                gap = behind.LeaderGap.Value - player.LeaderGap.Value;
            advice.Add(new("detras", gap is double g && double.IsFinite(g) && g >= 0
                ? $"Detrás: {behind.Driver.DisplayName} a {F(g)} s{(g < 1.0 ? ", defiende" : "")}."
                : $"Detrás: {behind.Driver.DisplayName} (gap —).", gap is < 1.0 ? 3 : 0));
        }
        if (player.WorldX is double px && player.WorldZ is double pz)
        {
            var nearest = snapshot.Cars.Where(c => !c.IsPlayer && c.WorldX is not null && c.WorldZ is not null)
                .Select(c => (Car: c, Dist: Math.Sqrt(Math.Pow(c.WorldX!.Value - px, 2) +
                                                       Math.Pow(c.WorldZ!.Value - pz, 2))))
                .OrderBy(x => x.Dist).FirstOrDefault();
            if (nearest.Car is not null && nearest.Dist < 30)
                advice.Add(new("cerca",
                    $"Coche cerca: {nearest.Car.Driver.DisplayName} a {nearest.Dist:0} m.", 3));
        }
        // Where to improve / where it went wrong: last sectors vs own best.
        var sectors = new[]
        {
            (Name: "S1", Last: player.Sector1Time, Best: player.BestSector1Time),
            (Name: "S2", Last: player.Sector2Time, Best: player.BestSector2Time),
            (Name: "S3", Last: player.Sector3Time, Best: player.BestSector3Time)
        }.Where(s => s.Last is not null && s.Best is not null)
         .Select(s => (s.Name, Loss: (s.Last!.Value - s.Best!.Value).TotalSeconds)).ToList();
        if (sectors.Count > 0)
        {
            var worst = sectors.OrderByDescending(s => s.Loss).First();
            advice.Add(new("mejora", worst.Loss > 0.05
                ? $"Dónde mejorar: {worst.Name}, pierdes {F(worst.Loss)} s contra tu mejor {worst.Name}."
                : "Sectores en tu mejor nivel: sigue así.", worst.Loss > 0.5 ? 2 : 0));
            var bestGain = sectors.OrderBy(s => s.Loss).First();
            if (bestGain.Loss < -0.01)
                advice.Add(new("fallo",
                    $"Mejoraste {bestGain.Name} en {F(-bestGain.Loss)} s: repite esa trazada.", 0));
        }
        else
            advice.Add(new("mejora", "Mejora por sectores: — (sin sectores comparables aún).", 0));
        if (player.LastLap is TimeSpan last && player.BestLap is TimeSpan best && last > best)
            advice.Add(new("fallo",
                $"Última vuelta {F((last - best).TotalSeconds)} s peor que tu mejor: revisa el sector señalado.", 1));
        return advice.OrderByDescending(a => a.Priority).ToList();
    }

    private static string F(double v) => v.ToString("0.0", CultureInfo.InvariantCulture);
}
