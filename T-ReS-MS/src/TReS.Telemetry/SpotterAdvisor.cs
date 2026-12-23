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
                ? $"Delante: {ahead.Driver.DisplayName} a {F2(g)} s."
                : $"Delante: {ahead.Driver.DisplayName} (gap —).", gap is < 1.0 ? 2 : 0));
        }
        if (idx >= 0 && idx < ordered.Count - 1)
        {
            var behind = ordered[idx + 1];
            double? gap = behind.IntervalGap?.Value;
            if (gap is null && behind.LeaderGap is not null && player.LeaderGap is not null)
                gap = behind.LeaderGap.Value - player.LeaderGap.Value;
            advice.Add(new("detras", gap is double g && double.IsFinite(g) && g >= 0
                ? $"Detrás: {behind.Driver.DisplayName} a {F2(g)} s{(g < 1.0 ? ", defiende" : "")}."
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
        // Track action from real telemetry: flags, session clock/laps,
        // tyres, multiclass traffic and the player's own standing.
        if (!string.IsNullOrWhiteSpace(snapshot.FlagLabel))
        {
            var flag = snapshot.FlagLabel!;
            var urgentFlag = flag.Contains("amarill", StringComparison.OrdinalIgnoreCase) ||
                             flag.Contains("yellow", StringComparison.OrdinalIgnoreCase) ||
                             flag.Contains("safety", StringComparison.OrdinalIgnoreCase) ||
                             flag.Contains("roja", StringComparison.OrdinalIgnoreCase) ||
                             flag.Contains("red", StringComparison.OrdinalIgnoreCase);
            advice.Add(new("bandera", $"Bandera: {flag}.", urgentFlag ? 3 : 1));
        }
        if (snapshot.TotalLaps is int totalLaps && player.CompletedLaps is int doneLaps)
        {
            var remaining = Math.Max(0, totalLaps - doneLaps);
            advice.Add(new("sesion",
                remaining == 0 ? "Última vuelta o carrera terminada."
                : remaining == 1 ? "Queda 1 vuelta."
                : $"Quedan {remaining} vueltas de {totalLaps}.",
                remaining <= 1 ? 2 : 0));
        }
        else if (snapshot.SessionTimeRemaining is TimeSpan remainingTime &&
                 remainingTime > TimeSpan.Zero)
        {
            advice.Add(new("sesion",
                $"Tiempo de sesión restante: {(int)remainingTime.TotalMinutes} min " +
                $"{remainingTime.Seconds:00} s.",
                remainingTime < TimeSpan.FromMinutes(2) ? 2 : 0));
        }
        if (!string.IsNullOrWhiteSpace(player.TyreCompound) || player.TyreAgeLaps is not null)
        {
            advice.Add(new("neumaticos",
                $"Neumáticos: {player.TyreCompound ?? "—"}" +
                (player.TyreAgeLaps is int tyreAge ? $", {tyreAge} vueltas de edad." : "."),
                player.TyreAgeLaps is > 25 ? 2 : 0));
        }
        if (player.InPits == true)
            advice.Add(new("boxes", "Estás en boxes / pit lane.", 1));
        // Multiclass traffic: a car of another class right ahead is
        // traffic to clear (or a faster class about to lap Ivan).
        var playerClass = MulticlassTower.NormalizeClass(player.Driver.VehicleClass);
        if (idx > 0 && playerClass is not null)
        {
            var aheadCar = ordered[idx - 1];
            var aheadClass = MulticlassTower.NormalizeClass(aheadCar.Driver.VehicleClass);
            var trafficGap = player.IntervalGap?.Value;
            if (aheadClass is not null &&
                !string.Equals(aheadClass, playerClass, StringComparison.OrdinalIgnoreCase) &&
                trafficGap is double tg && double.IsFinite(tg) && tg < 2.0)
            {
                advice.Add(new("trafico",
                    $"Tráfico {aheadClass} delante a {F2(tg)} s: {aheadCar.Driver.DisplayName}.",
                    tg < 1.0 ? 2 : 1));
            }
        }
        if (player.OverallPosition is int overall)
        {
            var classText = playerClass is null
                ? string.Empty
                : player.ClassPosition is int classPos
                    ? $" · {playerClass} P{classPos}"
                    : $" · {playerClass}";
            advice.Add(new("posicion",
                $"Posición P{overall} de {snapshot.Cars.Count}{classText}.", 0));
        }
        if (player.LastLap is TimeSpan last && player.BestLap is TimeSpan best && last > best)
            advice.Add(new("fallo",
                $"Última vuelta {F((last - best).TotalSeconds)} s peor que tu mejor: revisa el sector señalado.", 1));
        return advice.OrderByDescending(a => a.Priority).ToList();
    }

    private static string F(double v) =>
        v.ToString("0.0", CultureInfo.InvariantCulture).Replace('.', ',');
    private static string F2(double v) =>
        v.ToString("0.00", CultureInfo.InvariantCulture).Replace('.', ',');
}

/// <summary>
/// Side-by-side / proximity spotter with memory. Heading is derived from
/// the player's own movement between snapshots (no simulator heading
/// field exists in the model), then each rival's relative position is
/// split into longitudinal (ahead/behind) and lateral (left/right)
/// metres in the world X/Z plane (right-handed, Y up: right vector is
/// (-headingZ, headingX)). Emits an event when a car gets alongside,
/// stays quiet while it remains there (the caller's cooldown decides
/// repeats), and announces "libre" when the side clears. Cars in pits
/// and distant cars never trigger it; without world coordinates or
/// movement it says nothing instead of inventing a side.
/// </summary>
public sealed class SpotterProximityTracker
{
    public const double AlongsideLongitudinalMeters = 7.0;
    public const double AlongsideLateralMinMeters = 1.2;
    public const double AlongsideLateralMaxMeters = 7.0;
    public const double CloseBehindMeters = 12.0;

    private (double X, double Z)? _lastPlayerPoint;
    private (double X, double Z)? _heading;
    private readonly HashSet<string> _alongside = new(StringComparer.Ordinal);
    private readonly Dictionary<string, (DateTimeOffset At, double Longitudinal)> _lastLongitudinal =
        new(StringComparer.Ordinal);

    public IReadOnlyList<SpotterAdvice> Observe(SessionSnapshot? snapshot)
    {
        var advice = new List<SpotterAdvice>();
        var player = snapshot?.Cars.FirstOrDefault(c => c.IsPlayer);
        var playerPoint = player is null ? null : WorldPoint(player);
        if (snapshot is null || player is null || playerPoint is null)
        {
            _alongside.Clear();
            return advice;
        }

        if (_lastPlayerPoint is { } last)
        {
            var dx = playerPoint.Value.X - last.X;
            var dz = playerPoint.Value.Z - last.Z;
            var moved = Math.Sqrt(dx * dx + dz * dz);
            if (moved >= 2.0 && moved < 200.0)
                _heading = (dx / moved, dz / moved);
        }
        _lastPlayerPoint = playerPoint;
        if (_heading is not { } heading)
            return advice;

        var right = (-heading.Z, heading.X);
        var nowAlongside = new HashSet<string>(StringComparer.Ordinal);
        foreach (var car in snapshot.Cars)
        {
            if (car.IsPlayer || car.InPits == true)
                continue;
            var point = WorldPoint(car);
            if (point is null)
                continue;
            var relX = point.Value.X - playerPoint.Value.X;
            var relZ = point.Value.Z - playerPoint.Value.Z;
            var longitudinal = relX * heading.X + relZ * heading.Z;
            var lateral = relX * right.Item1 + relZ * right.Item2;
            var distance = Math.Sqrt(relX * relX + relZ * relZ);
            var id = car.ParticipantId ?? car.Driver.DriverId;
            var side = lateral >= 0 ? "derecha" : "izquierda";
            var classText = MulticlassTower.NormalizeClass(car.Driver.VehicleClass) is { } cls
                ? $" ({cls}{(car.ClassPosition is int cp ? $" P{cp}" : string.Empty)})"
                : string.Empty;

            var movement = string.Empty;
            if (_lastLongitudinal.TryGetValue(id, out var previousLongitudinal))
            {
                var elapsed = (snapshot.SourceTimestamp - previousLongitudinal.At).TotalSeconds;
                if (elapsed >= 0.4 && elapsed <= 5)
                {
                    var rate = (longitudinal - previousLongitudinal.Longitudinal) / elapsed;
                    // Longitudinal is positive ahead of the player. A
                    // falling value while the rival is still ahead means
                    // the player is closing, not leaving them behind; a
                    // rising value well ahead means they are escaping.
                    movement = rate > 0.8
                        ? longitudinal > 2.0 ? " Se te escapa."
                            : longitudinal < -2.0 ? " Te está recortando."
                            : " Te está pasando."
                        : rate < -0.8
                            ? longitudinal > 0 ? " Le estás recortando."
                                : " Lo estás dejando atrás."
                            : " Aguanta a tu altura.";
                }
            }
            if (!_lastLongitudinal.TryGetValue(id, out var stored) ||
                (snapshot.SourceTimestamp - stored.At).TotalSeconds >= 0.4)
                _lastLongitudinal[id] = (snapshot.SourceTimestamp, longitudinal);

            if (Math.Abs(longitudinal) <= AlongsideLongitudinalMeters &&
                Math.Abs(lateral) >= AlongsideLateralMinMeters &&
                Math.Abs(lateral) <= AlongsideLateralMaxMeters)
            {
                var key = $"{id}|{side}";
                nowAlongside.Add(key);
                advice.Add(new(
                    $"paralelo-{side}-{id}",
                    $"¡Coche en paralelo a tu {side}! {car.Driver.DisplayName}{classText}, " +
                    $"a {Math.Abs(lateral).ToString("0.0", CultureInfo.InvariantCulture).Replace('.', ',')} m de lado" +
                    (Math.Abs(longitudinal) < 2.0
                        ? ", a tu altura."
                        : longitudinal > 0
                            ? $", {longitudinal.ToString("0.0", CultureInfo.InvariantCulture).Replace('.', ',')} m por delante."
                            : $", {(-longitudinal).ToString("0.0", CultureInfo.InvariantCulture).Replace('.', ',')} m por detrás.") +
                    movement,
                    3));
            }
            else if (longitudinal < -2.0 && longitudinal >= -CloseBehindMeters &&
                     Math.Abs(lateral) <= AlongsideLateralMaxMeters)
            {
                advice.Add(new(
                    $"pegado-detras-{id}",
                    $"Coche pegado detrás, ligeramente a tu {side}: " +
                    $"{car.Driver.DisplayName}{classText} a {distance.ToString("0.0", CultureInfo.InvariantCulture).Replace('.', ',')} m.",
                    2));
            }
            else if (longitudinal > 2.0 && longitudinal <= CloseBehindMeters &&
                     Math.Abs(lateral) <= AlongsideLateralMaxMeters)
            {
                advice.Add(new(
                    $"pegado-delante-{id}",
                    $"Coche justo delante, ligeramente a tu {side}: " +
                    $"{car.Driver.DisplayName}{classText} a {distance.ToString("0.0", CultureInfo.InvariantCulture).Replace('.', ',')} m.",
                    1));
            }
        }

        foreach (var gone in _alongside.Where(key => !nowAlongside.Contains(key)))
        {
            var side = gone.Split('|')[^1];
            advice.Add(new($"libre-{side}", $"Libre a tu {side}.", 2));
        }
        _alongside.Clear();
        foreach (var key in nowAlongside)
            _alongside.Add(key);
        return advice.OrderByDescending(a => a.Priority).ToList();
    }

    private static (double X, double Z)? WorldPoint(CarTelemetry car)
    {
        var position = car.WorldPosition ?? car.Position;
        if (position is { Kind: PositionKind.World3D, X: double x, Z: double z } &&
            double.IsFinite(x) && double.IsFinite(z))
            return (x, z);
        if (car.WorldX is double wx && car.WorldZ is double wz &&
            double.IsFinite(wx) && double.IsFinite(wz))
            return (wx, wz);
        return null;
    }
}
