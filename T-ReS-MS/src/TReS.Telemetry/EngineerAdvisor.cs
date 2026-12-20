using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using TReS.Domain;

namespace TReS.Telemetry;

/// <summary>One setup field that changed between two observations.</summary>
public sealed record SetupChange(string Field, string Before, string After)
{
    public override string ToString() => $"{Field} {Before} → {After}";
}

/// <summary>
/// Watches the player setup and remembers the last change together with the
/// player's best sectors at that moment, so the engineer can later say with
/// numbers whether the change helped or hurt. A change is only recorded
/// when the setup actually differs; fuel load alone (it burns off and is
/// refilled) does not count as a setup change.
/// </summary>
public sealed class SetupChangeTracker
{
    private CarSetup? _lastSetup;
    private string? _sessionKey;

    public IReadOnlyList<SetupChange> LastChanges { get; private set; } = Array.Empty<SetupChange>();
    public DateTimeOffset? LastChangeAt { get; private set; }

    /// <summary>Player best sectors when the last change was detected.</summary>
    public IReadOnlyList<TimeSpan?> BestSectorsAtChange { get; private set; } =
        new TimeSpan?[] { null, null, null };

    public void Reset()
    {
        _lastSetup = null;
        _sessionKey = null;
        LastChanges = Array.Empty<SetupChange>();
        LastChangeAt = null;
        BestSectorsAtChange = new TimeSpan?[] { null, null, null };
    }

    public void Observe(SessionSnapshot snapshot, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        var sessionKey = $"{snapshot.SimulatorId}|{snapshot.SessionId}|{snapshot.TrackId}|{snapshot.Phase}";
        if (_sessionKey is not null && sessionKey != _sessionKey)
            Reset();
        _sessionKey = sessionKey;

        var setup = snapshot.PlayerSetup;
        if (setup is null)
            return;
        if (_lastSetup is not null)
        {
            var changes = Diff(_lastSetup, setup);
            if (changes.Count > 0)
            {
                LastChanges = changes;
                LastChangeAt = now;
                var player = snapshot.Cars.FirstOrDefault(car => car.IsPlayer);
                BestSectorsAtChange = new TimeSpan?[]
                {
                    player?.BestSector1Time, player?.BestSector2Time, player?.BestSector3Time
                };
            }
        }

        _lastSetup = setup;
    }

    public static IReadOnlyList<SetupChange> Diff(CarSetup before, CarSetup after)
    {
        ArgumentNullException.ThrowIfNull(before);
        ArgumentNullException.ThrowIfNull(after);
        var changes = new List<SetupChange>();
        void Int(string field, int oldValue, int newValue)
        {
            if (oldValue != newValue)
                changes.Add(new SetupChange(field,
                    oldValue.ToString(CultureInfo.InvariantCulture),
                    newValue.ToString(CultureInfo.InvariantCulture)));
        }

        void Double(string field, double oldValue, double newValue, string format)
        {
            if (Math.Abs(oldValue - newValue) > 0.0005)
                changes.Add(new SetupChange(field,
                    oldValue.ToString(format, CultureInfo.InvariantCulture),
                    newValue.ToString(format, CultureInfo.InvariantCulture)));
        }

        Int("Alerón delantero", before.FrontWing, after.FrontWing);
        Int("Alerón trasero", before.RearWing, after.RearWing);
        Int("Diferencial con gas", before.DifferentialOnThrottlePercent, after.DifferentialOnThrottlePercent);
        Int("Diferencial sin gas", before.DifferentialOffThrottlePercent, after.DifferentialOffThrottlePercent);
        Double("Caída delantera", before.FrontCamberDegrees, after.FrontCamberDegrees, "0.00");
        Double("Caída trasera", before.RearCamberDegrees, after.RearCamberDegrees, "0.00");
        Double("Convergencia delantera", before.FrontToeDegrees, after.FrontToeDegrees, "0.00");
        Double("Convergencia trasera", before.RearToeDegrees, after.RearToeDegrees, "0.00");
        Int("Suspensión delantera", before.FrontSuspension, after.FrontSuspension);
        Int("Suspensión trasera", before.RearSuspension, after.RearSuspension);
        Int("Barra estabilizadora delantera", before.FrontAntiRollBar, after.FrontAntiRollBar);
        Int("Barra estabilizadora trasera", before.RearAntiRollBar, after.RearAntiRollBar);
        Int("Altura delantera", before.FrontRideHeight, after.FrontRideHeight);
        Int("Altura trasera", before.RearRideHeight, after.RearRideHeight);
        Int("Presión de freno", before.BrakePressurePercent, after.BrakePressurePercent);
        Int("Reparto de freno", before.BrakeBiasPercent, after.BrakeBiasPercent);
        if (before.EngineBrakingPercent is int oldEngine && after.EngineBrakingPercent is int newEngine)
            Int("Freno motor", oldEngine, newEngine);
        string[] wheels = { "Presión DI", "Presión DD", "Presión TI", "Presión TD" };
        for (var wheel = 0; wheel < 4 && wheel < before.TyrePressuresPsi.Count &&
             wheel < after.TyrePressuresPsi.Count; wheel++)
            Double(wheels[wheel], before.TyrePressuresPsi[wheel], after.TyrePressuresPsi[wheel], "0.0");
        Int("Lastre", before.Ballast, after.Ballast);
        return changes;
    }
}

/// <summary>
/// One engineer recommendation. The engineer only recommends: Ivan applies
/// any adjustment himself in the garage, because UDP telemetry is read-only
/// and the app cannot change the game's setup.
/// </summary>
public sealed record EngineerRecommendation(
    string Key,
    string Title,
    string Detail,
    string Confidence,
    string VoiceText);

/// <summary>
/// Deterministic engineer rules over real reported data. Every
/// recommendation carries its numeric reason; with insufficient data the
/// advisor says so instead of giving generic advice. It never claims to
/// know corner geometry: sector advice is conditional ("prueba y compara").
/// </summary>
public static class EngineerAdvisor
{
    public static IReadOnlyList<EngineerRecommendation> Advise(
        SessionSnapshot snapshot,
        EngineerSectorReport report,
        SetupChangeTracker? setupChanges = null)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        ArgumentNullException.ThrowIfNull(report);
        var recommendations = new List<EngineerRecommendation>();
        var player = snapshot.Cars.FirstOrDefault(car => car.IsPlayer);
        if (player is null)
        {
            recommendations.Add(NoData("La fuente no identifica tu coche en esta sesión."));
            return recommendations;
        }

        var layout = EngineerLayoutSelector.Select(snapshot.Phase);
        if (layout is EngineerLayout.Qualifying or EngineerLayout.Practice)
            AdviseSectors(snapshot, report, player, setupChanges, recommendations);
        if (layout == EngineerLayout.Race)
            AdviseRace(snapshot, player, recommendations);
        AdvisePressures(snapshot, recommendations);
        AdviseSetupChangeEffect(snapshot, player, setupChanges, recommendations);

        if (recommendations.Count == 0)
        {
            recommendations.Add(NoData(layout == EngineerLayout.Race
                ? "Sin recomendación todavía: faltan gaps o vueltas de referencia."
                : "Sin recomendación: faltan vueltas de referencia con sectores completos."));
        }

        return recommendations;
    }

    private static EngineerRecommendation NoData(string detail) => new(
        "sin-datos", "Sin recomendación", detail, "—",
        "Sin recomendación todavía. Faltan datos de referencia.");

    private static void AdviseSectors(
        SessionSnapshot snapshot,
        EngineerSectorReport report,
        CarTelemetry player,
        SetupChangeTracker? setupChanges,
        List<EngineerRecommendation> recommendations)
    {
        var weakest = report.WeakestSector;
        var strongest = report.StrongestSector;
        if (weakest?.DeltaToAbsoluteBest is TimeSpan delta && delta.TotalSeconds >= 0.150)
        {
            var setup = snapshot.PlayerSetup;
            var suggestion = setup is not null
                ? $"Prueba +1 de alerón delantero (ahora {setup.FrontWing}) en la próxima salida y compara el S{weakest.Sector}; si no mejora, vuelve atrás."
                : $"En la próxima salida prueba un cambio pequeño de apoyo delantero y compara el S{weakest.Sector}.";
            recommendations.Add(new EngineerRecommendation(
                $"sector-debil-{weakest.Sector}",
                $"Pierdes en el S{weakest.Sector}",
                $"Tu mejor S{weakest.Sector} está a {Seconds(delta)} del mejor del sector" +
                (weakest.PlayerRank is int rank ? $" (P{rank} en ese sector)" : string.Empty) +
                (strongest is not null && strongest.Sector != weakest.Sector
                    ? $"; tu sector fuerte es el S{strongest.Sector}."
                    : ".") +
                $" {suggestion} Tú aplicas el ajuste en boxes.",
                "media",
                $"Pierdes {SpokenSeconds(delta)} en el sector {weakest.Sector}. " +
                (setup is not null
                    ? $"Prueba un punto más de alerón delantero y compara."
                    : "Prueba un cambio pequeño de apoyo delantero y compara.")));
        }
        else if (weakest is not null && report.TheoreticalBestLap is not null &&
                 report.PlayerBestLap is not null &&
                 report.PlayerBestLap.Value - report.TheoreticalBestLap.Value >= TimeSpan.FromMilliseconds(200))
        {
            var gain = report.PlayerBestLap.Value - report.TheoreticalBestLap.Value;
            recommendations.Add(new EngineerRecommendation(
                "vuelta-teorica",
                "Hay vuelta en tus sectores",
                $"Tu vuelta teórica es {Seconds(gain)} mejor que tu mejor vuelta: " +
                "junta tus tres sectores en una vuelta lanzada antes de tocar el setup.",
                "alta",
                $"Tu vuelta teórica es {SpokenSeconds(gain)} mejor que tu mejor vuelta. Junta los sectores antes de tocar el setup."));
        }

        if (report.EliminationCutPosition is int cut &&
            player.OverallPosition is int position)
        {
            if (position > cut)
            {
                recommendations.Add(new EngineerRecommendation(
                    "corte-fuera",
                    "Fuera del corte",
                    $"Estás P{position} y el corte está en P{cut}: necesitas mejorar tu mejor vuelta en la próxima salida.",
                    "alta",
                    $"Estás fuera del corte, P{position}. Necesitas mejorar en la próxima salida."));
            }
            else if (position >= cut - 1)
            {
                recommendations.Add(new EngineerRecommendation(
                    "corte-riesgo",
                    "En riesgo de eliminación",
                    $"Estás P{position}, a {cut - position + 1} puesto(s) de caer fuera del corte P{cut}.",
                    "alta",
                    $"P{position}, en riesgo de eliminación. El corte está en P{cut}."));
            }
        }
    }

    private static void AdviseRace(
        SessionSnapshot snapshot,
        CarTelemetry player,
        List<EngineerRecommendation> recommendations)
    {
        var ahead = Neighbour(snapshot, player, ahead: true);
        var behind = Neighbour(snapshot, player, ahead: false);
        var gapAhead = player.IntervalGap?.Value;
        var gapBehind = behind?.IntervalGap?.Value;

        if (gapAhead is double aheadGap && aheadGap > 0 && aheadGap < 1.0 && ahead is not null)
        {
            recommendations.Add(new EngineerRecommendation(
                "ataque-drs",
                "A tiro del de delante",
                $"Gap con P{ahead.OverallPosition} {ahead.Driver.DisplayName}: {aheadGap:0.000} s. " +
                "Estás en ventana de DRS; prepara la salida de la última curva.",
                "alta",
                $"Gap con el de delante, {aheadGap:0.0} segundos. Estás en ventana de DRS."));
        }

        if (gapBehind is double behindGap && behindGap > 0 && behindGap < 1.0 && behind is not null)
        {
            var youngerTyres = behind.TyreAgeLaps is int behindAge &&
                               player.TyreAgeLaps is int playerAge && behindAge + 5 <= playerAge;
            recommendations.Add(new EngineerRecommendation(
                "defensa",
                "Te atacan por detrás",
                $"P{behind.OverallPosition} {behind.Driver.DisplayName} está a {behindGap:0.000} s" +
                (youngerTyres
                    ? $" con neumáticos {player.TyreAgeLaps - behind.TyreAgeLaps} vueltas más jóvenes: amenaza real de adelantamiento o undercut."
                    : ". Defiende el interior en las zonas de DRS."),
                "alta",
                $"El de detrás está a {behindGap:0.0} segundos. Defiende."));
        }

        var lapsRemaining = snapshot.TotalLaps is int total && player.CompletedLaps is int completed
            ? total - completed
            : (int?)null;
        if (player.TyreAgeLaps is int tyreAge && tyreAge >= 25 &&
            lapsRemaining is int remaining && remaining > 8)
        {
            recommendations.Add(new EngineerRecommendation(
                "ventana-parada",
                "Ventana de parada abierta",
                $"Neumático {player.TyreCompound ?? ""} con {tyreAge} vueltas y quedan {remaining}: " +
                "parar ahora te deja un stint final razonable (estimación, sin tráfico calculado).",
                "media",
                $"Neumático con {tyreAge} vueltas. Ventana de parada abierta."));
        }

        if (player.FuelRemainingLaps is double fuelLaps &&
            lapsRemaining is int lapsLeft && fuelLaps < lapsLeft + 0.5)
        {
            recommendations.Add(new EngineerRecommendation(
                "combustible",
                "Combustible justo",
                $"El juego estima {fuelLaps:0.0} vueltas de combustible y quedan {lapsLeft}: " +
                "levanta y planea en las frenadas fuertes o baja el modo motor.",
                "alta",
                "Combustible justo para terminar. Ahorra en las frenadas fuertes."));
        }

        // Pace trend from the player's real lap history.
        var history = snapshot.PlayerLapHistory;
        if (history.Count >= 6)
        {
            var recent = history.Skip(history.Count - 3).Average(lap => lap.TotalSeconds);
            var earlier = history.Skip(history.Count - 6).Take(3).Average(lap => lap.TotalSeconds);
            if (recent - earlier >= 0.5)
            {
                recommendations.Add(new EngineerRecommendation(
                    "degradacion",
                    "Ritmo cayendo",
                    $"Últimas 3 vueltas {recent - earlier:0.000} s más lentas que las 3 anteriores: " +
                    "degradación clara; valora parar o cuidar el neumático.",
                    "media",
                    "El ritmo está cayendo por degradación. Valora parar o cuidar el neumático."));
            }
        }
    }

    private static void AdvisePressures(
        SessionSnapshot snapshot,
        List<EngineerRecommendation> recommendations)
    {
        var setup = snapshot.PlayerSetup;
        if (setup is null || setup.TyrePressuresPsi.Count != 4)
            return;
        var front = (setup.TyrePressuresPsi[0] + setup.TyrePressuresPsi[1]) / 2;
        var rear = (setup.TyrePressuresPsi[2] + setup.TyrePressuresPsi[3]) / 2;
        if (front > 26.0)
        {
            recommendations.Add(new EngineerRecommendation(
                "presion-delantera-alta",
                "Presión delantera alta",
                $"Llevas {front:0.0} psi delante, por encima del rango típico (21-26). " +
                "Prueba bajar 0.5 psi y compara el sector débil. Tú aplicas el ajuste en boxes.",
                "baja",
                "Presión delantera alta. Prueba bajar medio psi y compara."));
        }
        else if (front < 21.0)
        {
            recommendations.Add(new EngineerRecommendation(
                "presion-delantera-baja",
                "Presión delantera baja",
                $"Llevas {front:0.0} psi delante, por debajo del rango típico (21-26). " +
                "Prueba subir 0.5 psi y compara. Tú aplicas el ajuste en boxes.",
                "baja",
                "Presión delantera baja. Prueba subir medio psi y compara."));
        }

        if (rear > 24.5)
        {
            recommendations.Add(new EngineerRecommendation(
                "presion-trasera-alta",
                "Presión trasera alta",
                $"Llevas {rear:0.0} psi detrás, por encima del rango típico (19.5-24.5). " +
                "Prueba bajar 0.5 psi si el coche patina al acelerar. Tú aplicas el ajuste en boxes.",
                "baja",
                "Presión trasera alta. Prueba bajar medio psi si patina al acelerar."));
        }
    }

    private static void AdviseSetupChangeEffect(
        SessionSnapshot snapshot,
        CarTelemetry player,
        SetupChangeTracker? setupChanges,
        List<EngineerRecommendation> recommendations)
    {
        if (setupChanges is null || setupChanges.LastChanges.Count == 0)
            return;
        var current = new TimeSpan?[]
        {
            player.BestSector1Time, player.BestSector2Time, player.BestSector3Time
        };
        for (var sector = 0; sector < 3; sector++)
        {
            var before = setupChanges.BestSectorsAtChange[sector];
            var now = current[sector];
            if (before is null || now is null)
                continue;
            var delta = now.Value - before.Value;
            if (delta <= TimeSpan.FromMilliseconds(-30))
            {
                recommendations.Add(new EngineerRecommendation(
                    $"cambio-mejora-s{sector + 1}",
                    "El cambio ha funcionado",
                    $"{string.Join(", ", setupChanges.LastChanges)}: tu mejor S{sector + 1} " +
                    $"ha mejorado {Seconds(-delta)} desde el cambio. Mantén el ajuste.",
                    "media",
                    $"El cambio ha funcionado: el sector {sector + 1} ha mejorado {SpokenSeconds(-delta)}. Mantén el ajuste."));
                return;
            }

            if (delta >= TimeSpan.FromMilliseconds(100))
            {
                // Best sectors never get worse within a session, so this is
                // defensive only; kept for sources that reset history.
                recommendations.Add(new EngineerRecommendation(
                    $"cambio-empeora-s{sector + 1}",
                    "El cambio no ha funcionado",
                    $"{string.Join(", ", setupChanges.LastChanges)}: tu mejor S{sector + 1} " +
                    $"es {Seconds(delta)} peor desde el cambio. Valora volver atrás.",
                    "media",
                    $"El cambio no ha funcionado en el sector {sector + 1}. Valora volver atrás."));
                return;
            }
        }
    }

    private static CarTelemetry? Neighbour(SessionSnapshot snapshot, CarTelemetry player, bool ahead)
    {
        if (player.OverallPosition is not int position)
            return null;
        return ahead
            ? snapshot.Cars
                .Where(car => car.OverallPosition is int pos && pos < position)
                .OrderByDescending(car => car.OverallPosition)
                .FirstOrDefault()
            : snapshot.Cars
                .Where(car => car.OverallPosition is int pos && pos > position)
                .OrderBy(car => car.OverallPosition)
                .FirstOrDefault();
    }

    private static string Seconds(TimeSpan value) =>
        value.TotalSeconds.ToString("0.000", CultureInfo.InvariantCulture) + " s";

    private static string SpokenSeconds(TimeSpan value) =>
        value.TotalSeconds.ToString("0.0", CultureInfo.InvariantCulture).Replace('.', ',') + " segundos";
}
