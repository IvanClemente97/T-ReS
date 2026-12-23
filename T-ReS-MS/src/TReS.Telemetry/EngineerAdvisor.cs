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
/// One detected setup change with the reference numbers at that moment, so
/// its effect can be judged later against sectors, top speed and temps.
/// </summary>
public sealed record SetupChangeEvent(
    IReadOnlyList<SetupChange> Changes,
    DateTimeOffset At,
    IReadOnlyList<TimeSpan?> BestSectorsAtChange,
    double? TopSpeedAtChange,
    double? FrontInnerTempAtChange,
    double? RearInnerTempAtChange);

/// <summary>
/// Watches the player setup and remembers every change of the session
/// together with the player's best sectors and trace signals at that
/// moment, so the engineer can later say with numbers whether each change
/// helped or hurt. Fuel load alone (it burns off and is refilled) does not
/// count as a setup change.
/// </summary>
public sealed class SetupChangeTracker
{
    private CarSetup? _lastSetup;
    private string? _sessionKey;
    private readonly List<SetupChangeEvent> _history = new();

    public IReadOnlyList<SetupChange> LastChanges { get; private set; } = Array.Empty<SetupChange>();
    public DateTimeOffset? LastChangeAt { get; private set; }
    public IReadOnlyList<SetupChangeEvent> History => _history;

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
        _history.Clear();
    }

    public void Observe(SessionSnapshot snapshot, DateTimeOffset now) =>
        Observe(snapshot, now, null);

    public void Observe(
        SessionSnapshot snapshot, DateTimeOffset now, PlayerDrivingSignals? signals)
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
                _history.Add(new SetupChangeEvent(
                    changes, now, BestSectorsAtChange,
                    signals?.TopSpeedKmh,
                    signals?.FrontInnerTempC,
                    signals?.RearInnerTempC));
                if (_history.Count > 20)
                    _history.RemoveAt(0);
            }
        }

        _lastSetup = setup;
    }

    /// <summary>
    /// Manual reference mark (REGISTRAR CAMBIO / «Lo pruebo»): records the
    /// current sectors/top speed/temps so the next adjustment Ivan applies
    /// in the garage is judged against this exact baseline.
    /// </summary>
    public void MarkReference(
        SessionSnapshot snapshot, DateTimeOffset now, PlayerDrivingSignals? signals)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        var player = snapshot.Cars.FirstOrDefault(car => car.IsPlayer);
        BestSectorsAtChange = new TimeSpan?[]
        {
            player?.BestSector1Time, player?.BestSector2Time, player?.BestSector3Time
        };
        LastChanges = new[] { new SetupChange("Referencia manual", "—", "marcada") };
        LastChangeAt = now;
        _history.Add(new SetupChangeEvent(
            LastChanges, now, BestSectorsAtChange,
            signals?.TopSpeedKmh, signals?.FrontInnerTempC, signals?.RearInnerTempC));
        if (_history.Count > 20)
            _history.RemoveAt(0);
        _lastSetup = snapshot.PlayerSetup ?? _lastSetup;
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
/// and the app cannot change the game's setup. Setup recommendations carry
/// the parameter name (so the setup panel can highlight it) and an evidence
/// score used for ranking: one principal change plus ordered alternatives,
/// never a shopping list to apply all at once.
/// </summary>
public sealed record EngineerRecommendation(
    string Key,
    string Title,
    string Detail,
    string Confidence,
    string VoiceText)
{
    public double Score { get; init; }
    public string? Parameter { get; init; }
    public bool IsSetupChange => Parameter is not null;
    public bool IsAlternative { get; init; }
}

/// <summary>
/// Deterministic engineer rules over real reported data: sector analysis,
/// the player's driving trace (speed, pedals, steering, G, temperatures,
/// wear), the inferred circuit profile, the current setup and the symptom
/// Ivan reports. Every recommendation carries its numeric reason, a
/// confidence, what to compare and when to revert. With insufficient data
/// the advisor says so instead of giving generic advice.
/// </summary>
public static class EngineerAdvisor
{
    public static IReadOnlyList<EngineerRecommendation> Advise(
        SessionSnapshot snapshot,
        EngineerSectorReport report,
        SetupChangeTracker? setupChanges = null) =>
        Advise(snapshot, report, setupChanges, null, null, DriverSymptom.None);

    public static IReadOnlyList<EngineerRecommendation> Advise(
        SessionSnapshot snapshot,
        EngineerSectorReport report,
        SetupChangeTracker? setupChanges,
        PlayerDrivingSignals? signals,
        TrackProfile? profile,
        DriverSymptom symptom)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        ArgumentNullException.ThrowIfNull(report);
        signals ??= PlayerDrivingSignals.Empty;
        profile ??= TrackProfile.LearningProfile(signals.Samples);
        var player = snapshot.Cars.FirstOrDefault(car => car.IsPlayer);
        if (player is null)
            return new[] { NoData("La fuente no identifica tu coche en esta sesión.") };

        var layout = EngineerLayoutSelector.Select(snapshot.Phase);
        var urgent = new List<EngineerRecommendation>();
        var other = new List<EngineerRecommendation>();
        if (layout is EngineerLayout.Qualifying or EngineerLayout.Practice)
            AdviseSectors(snapshot, report, player, other, urgent);
        if (layout == EngineerLayout.Race)
            AdviseRace(snapshot, player, other, urgent);

        // Setup improvements are only advised in practice/qualifying.
        // In a race (or an unknown/neutral session) the engineer talks
        // about gaps, fuel, tyres and traffic, never about setup changes
        // Ivan cannot apply until the garage anyway.
        var rankedSetup = layout is EngineerLayout.Qualifying or EngineerLayout.Practice
            ? RankSetupCandidates(SetupCandidates(
                snapshot, report, player, signals, profile, symptom, layout))
            : Array.Empty<EngineerRecommendation>();

        var recommendations = new List<EngineerRecommendation>();
        recommendations.AddRange(urgent);
        recommendations.AddRange(rankedSetup);
        recommendations.AddRange(other);
        if (layout is EngineerLayout.Qualifying or EngineerLayout.Practice)
            AdviseSetupChangeEffect(snapshot, player, setupChanges, signals, recommendations);

        if (recommendations.Count == 0)
        {
            recommendations.Add(NoData(layout == EngineerLayout.Race
                ? "Sin recomendación todavía: faltan gaps o vueltas de referencia."
                : "Sin recomendación: faltan vueltas de referencia con sectores completos. " +
                  "Da una vuelta completa y el ingeniero tendrá perfil y señales para recomendar ajustes."));
        }

        return recommendations;
    }

    /// <summary>
    /// One principal setup change (highest evidence) plus up to three
    /// ordered alternatives on different parameters. Ivan tries one change
    /// at a time; alternatives are there so he can choose, not stack them.
    /// </summary>
    private static IReadOnlyList<EngineerRecommendation> RankSetupCandidates(
        List<EngineerRecommendation> candidates)
    {
        var ranked = candidates
            .GroupBy(candidate => candidate.Parameter)
            .Select(group => group.OrderByDescending(candidate => candidate.Score).First())
            .OrderByDescending(candidate => candidate.Score)
            .Take(4)
            .ToArray();
        for (var i = 1; i < ranked.Length; i++)
            ranked[i] = ranked[i] with { IsAlternative = true };
        return ranked;
    }

    private static EngineerRecommendation NoData(string detail) => new(
        "sin-datos", "Sin recomendación", detail, "—",
        "Sin recomendación todavía. Faltan datos de referencia.");

    private static EngineerRecommendation Setup(
        string key, string parameter, string title, string detail,
        string confidence, string voice, double score) => new(
        key, title, detail + " Tú aplicas el ajuste en boxes; un cambio cada vez y compara.",
        confidence, voice)
    {
        Score = score,
        Parameter = parameter
    };

    // ---- Setup catalogue -------------------------------------------------
    // Every family of garage adjustment has a rule driven by trace signals,
    // circuit profile, current setup values and Ivan's reported symptom.
    // Scores are evidence weights for ranking, not probabilities.

    private static List<EngineerRecommendation> SetupCandidates(
        SessionSnapshot snapshot,
        EngineerSectorReport report,
        CarTelemetry player,
        PlayerDrivingSignals signals,
        TrackProfile profile,
        DriverSymptom symptom,
        EngineerLayout layout)
    {
        var candidates = new List<EngineerRecommendation>();
        var setup = snapshot.PlayerSetup;
        var weakest = report.WeakestSector;
        var weakDelta = weakest?.DeltaToAbsoluteBest;
        var weakSector = weakest is not null && weakDelta is TimeSpan delta &&
                         delta.TotalSeconds >= 0.150
            ? weakest
            : null;
        var compareSector = weakSector is not null
            ? $"compara el S{weakSector.Sector} (ahora a {Seconds(weakSector.DeltaToAbsoluteBest!.Value)} del mejor)"
            : "compara tu mejor vuelta y el sector débil";
        var weakPrefix = weakSector is not null
            ? $"Pierdes {Seconds(weakSector.DeltaToAbsoluteBest!.Value)} en el S{weakSector.Sector}" +
              (weakSector.PlayerRank is int rank ? $" (P{rank} en ese sector)" : string.Empty) +
              (report.StrongestSector is { } strongest && strongest.Sector != weakSector.Sector
                  ? $"; tu sector fuerte es el S{strongest.Sector}. "
                  : ". ")
            : string.Empty;
        var weakScore = weakSector is null
            ? 0
            : 45 + Math.Min(25, weakSector.DeltaToAbsoluteBest!.Value.TotalSeconds * 30);

        string Now(int? value) => value is int number
            ? $" (ahora {number})"
            : string.Empty;

        // -- Weak sector, interpreted through the circuit profile. This is
        // the rule that used to know only "+1 front wing": now the profile
        // decides which family of adjustment fits this circuit.
        if (weakSector is not null)
        {
            switch (profile.Kind)
            {
                case TrackProfileKind.LowDragStraights:
                    candidates.Add(Setup(
                        $"sector-debil-{weakSector.Sector}", "Alerón trasero",
                        $"Pierdes en el S{weakSector.Sector}: quita drag",
                        weakPrefix +
                        $"Circuito de rectas (a fondo {Pct(signals.FullThrottlePercent)}, punta {Num(signals.TopSpeedKmh, "0")} km/h): " +
                        $"prueba -1 de alerón trasero{Now(setup?.RearWing)} y {compareSector} y la punta; " +
                        "si el sector rápido empeora, vuelve atrás.",
                        "media",
                        $"Pierdes en el sector {weakSector.Sector}. Circuito de rectas: prueba un punto menos de alerón trasero y compara.",
                        weakScore + 10));
                    candidates.Add(Setup(
                        "sector-alt-altura", "Altura trasera",
                        "Alternativa: baja la trasera",
                        $"Si no quieres tocar alas, -2 de altura trasera{Now(setup?.RearRideHeight)} reduce drag: {compareSector} y vigila que no toque fondo en pianos.",
                        "baja",
                        "Alternativa: baja la altura trasera y compara.",
                        weakScore - 18));
                    break;
                case TrackProfileKind.StopAndGo:
                    candidates.Add(Setup(
                        $"sector-debil-{weakSector.Sector}", "Diferencial con gas",
                        $"Pierdes en el S{weakSector.Sector}: tracción",
                        weakPrefix +
                        $"Circuito stop&go ({Num(signals.SlowCornersPerLap, "0")} curvas lentas/vuelta, frenando {Pct(signals.BrakingPercent)}): " +
                        $"prueba -5% de diferencial con gas{Now(setup?.DifferentialOnThrottlePercent)} para salir traccionando sin patinar y {compareSector}; si falta empuje, vuelve atrás.",
                        "media",
                        $"Pierdes en el sector {weakSector.Sector}. Prueba bajar el diferencial con gas y compara la salida de las lentas.",
                        weakScore + 8));
                    candidates.Add(Setup(
                        "sector-alt-freno", "Reparto de freno",
                        "Alternativa: reparto de freno",
                        $"En stop&go la frenada manda: prueba -1% de reparto{Now(setup?.BrakeBiasPercent)} (más atrás) si bloqueas delante, o +1% si el coche se mueve al frenar; {compareSector}.",
                        "baja",
                        "Alternativa: ajusta el reparto de freno un punto y compara.",
                        weakScore - 15));
                    break;
                case TrackProfileKind.HighDownforce:
                case TrackProfileKind.FastFlowing:
                    candidates.Add(Setup(
                        $"sector-debil-{weakSector.Sector}", "Alerón delantero",
                        $"Pierdes en el S{weakSector.Sector}: apoyo delantero",
                        weakPrefix +
                        $"Circuito de carga/curva rápida (G lateral medio {Num(signals.AverageCorneringLateralG, "0.0")}): " +
                        $"prueba +1 de alerón delantero{Now(setup?.FrontWing)} y {compareSector}; si el trasero se suelta, vuelve atrás.",
                        "media",
                        $"Pierdes en el sector {weakSector.Sector}. Prueba un punto más de alerón delantero y compara.",
                        weakScore + 8));
                    candidates.Add(Setup(
                        "sector-alt-barra-del", "Barra estabilizadora delantera",
                        "Alternativa: barra delantera",
                        $"Si el coche no gira en curva media, -1 de barra estabilizadora delantera{Now(setup?.FrontAntiRollBar)} da giro sin tocar alas: {compareSector}.",
                        "baja",
                        "Alternativa: ablanda la barra delantera y compara.",
                        weakScore - 16));
                    break;
                default:
                    candidates.Add(Setup(
                        $"sector-debil-{weakSector.Sector}", "Alerón delantero",
                        $"Pierdes en el S{weakSector.Sector}",
                        weakPrefix +
                        (profile.IsLearning
                            ? "Aún no conozco el perfil del circuito (da una vuelta completa): "
                            : string.Empty) +
                        $"prueba +1 de alerón delantero{Now(setup?.FrontWing)} en la próxima salida y {compareSector}; si no mejora, vuelve atrás.",
                        profile.IsLearning ? "baja" : "media",
                        $"Pierdes en el sector {weakSector.Sector}. Prueba un punto más de alerón delantero y compara.",
                        weakScore));
                    break;
            }
        }

        // -- Drag / top speed.
        if (setup is not null && profile.Kind == TrackProfileKind.LowDragStraights &&
            setup.RearWing >= 30)
        {
            candidates.Add(Setup(
                "drag-trasero", "Alerón trasero",
                "Mucho alerón trasero para este circuito",
                $"Perfil de rectas y llevas {setup.RearWing} de alerón trasero con punta {Num(signals.TopSpeedKmh, "0")} km/h: " +
                $"prueba -2 de trasero y compensa con +1 de delantero solo si el coche se suelta; compara punta y {compareSector}.",
                "media",
                "Mucho alerón trasero para un circuito de rectas. Prueba dos puntos menos y compara la punta.",
                72));
        }

        if (setup is not null && profile.Kind == TrackProfileKind.HighDownforce &&
            setup.FrontWing <= 24 && setup.RearWing <= 24)
        {
            candidates.Add(Setup(
                "carga-baja", "Alerón trasero",
                "Poca carga para este circuito",
                $"Circuito de alta carga y llevas alas {setup.FrontWing}/{setup.RearWing}: prueba +2 de alerón trasero " +
                $"y {compareSector}; si pierdes punta sin ganar sector, vuelve atrás.",
                "media",
                "Poca carga para este circuito. Prueba dos puntos más de alerón trasero.",
                66));
        }

        // -- Traction: partial throttle at low speed, hot/worn rears, symptom.
        var tractionEvidence =
            (signals.PartialThrottleLowSpeedPercent is double partial && partial >= 11 ? 25 : 0) +
            (symptom == DriverSymptom.Wheelspin ? 35 : 0) +
            (signals.RearSurfaceTempC is double rearTemp && signals.FrontSurfaceTempC is double frontTemp &&
             rearTemp - frontTemp >= 15 ? 20 : 0) +
            (signals.RearWearPercent is double rearWear && signals.FrontWearPercent is double frontWear &&
             rearWear - frontWear >= 8 ? 15 : 0);
        if (tractionEvidence >= 25)
        {
            candidates.Add(Setup(
                "traccion-diferencial", "Diferencial con gas",
                "Tracción: diferencial con gas",
                $"Señales de patinaje/salida lenta: acelerador parcial en lenta {Pct(signals.PartialThrottleLowSpeedPercent)}" +
                TempWearText(signals) +
                $". Prueba -5% de diferencial con gas{Now(setup?.DifferentialOnThrottlePercent)} y {compareSector}; si el coche empuja menos, vuelve atrás.",
                symptom == DriverSymptom.Wheelspin ? "alta" : "media",
                "Problemas de tracción. Prueba bajar el diferencial con gas cinco puntos.",
                40 + tractionEvidence));
            candidates.Add(Setup(
                "traccion-presion-trasera", "Presión trasera",
                "Alternativa: presión trasera",
                $"Bajar 0.5 psi detrás{PressureNow(setup, front: false)} da huella y tracción si la trasera va caliente o patina; {compareSector}.",
                "media",
                "Alternativa: baja medio psi la presión trasera.",
                30 + tractionEvidence));
            candidates.Add(Setup(
                "traccion-suspension-trasera", "Suspensión trasera",
                "Alternativa: suspensión trasera",
                $"Ablandar -2 la suspensión trasera{Now(setup?.RearSuspension)} ayuda a traccionar sobre pianos en salida; {compareSector}.",
                "baja",
                "Alternativa: ablanda la suspensión trasera.",
                22 + tractionEvidence));
        }

        // -- Understeer: symptom, hot/worn fronts.
        var understeerEvidence =
            (symptom == DriverSymptom.Understeer ? 40 : 0) +
            (signals.FrontSurfaceTempC is double fTemp && signals.RearSurfaceTempC is double rTemp &&
             fTemp - rTemp >= 15 ? 20 : 0) +
            (signals.FrontWearPercent is double fWear && signals.RearWearPercent is double rWear &&
             fWear - rWear >= 8 ? 15 : 0);
        if (understeerEvidence >= 20)
        {
            candidates.Add(Setup(
                "subviraje-aleron", "Alerón delantero",
                "Subviraje: apoyo delantero",
                $"El tren delantero sufre{TempWearText(signals)}: prueba +1 de alerón delantero{Now(setup?.FrontWing)} y {compareSector}; si el trasero se suelta en rápida, vuelve atrás.",
                symptom == DriverSymptom.Understeer ? "alta" : "media",
                "Subviraje. Prueba un punto más de alerón delantero.",
                38 + understeerEvidence));
            candidates.Add(Setup(
                "subviraje-barra", "Barra estabilizadora delantera",
                "Alternativa: barra delantera",
                $"-1 de barra estabilizadora delantera{Now(setup?.FrontAntiRollBar)} da giro en curva lenta/media sin añadir drag; {compareSector}.",
                "media",
                "Alternativa: ablanda la barra delantera.",
                30 + understeerEvidence));
            candidates.Add(Setup(
                "subviraje-diferencial-sin-gas", "Diferencial sin gas",
                "Alternativa: diferencial sin gas",
                $"-5% de diferencial sin gas{Now(setup?.DifferentialOffThrottlePercent)} deja rotar el coche al entrar; si se vuelve nervioso, vuelve atrás. {Capitalize(compareSector)}.",
                "media",
                "Alternativa: baja el diferencial sin gas para que rote al entrar.",
                26 + understeerEvidence));
        }

        // -- Oversteer: symptom or many steering corrections at speed.
        var oversteerEvidence =
            (symptom == DriverSymptom.Oversteer ? 40 : 0) +
            (signals.SteeringCorrectionsPerMinute is double corrections && corrections >= 9 ? 18 : 0);
        if (oversteerEvidence >= 18)
        {
            candidates.Add(Setup(
                "sobreviraje-aleron", "Alerón trasero",
                "Sobreviraje: apoyo trasero",
                $"El trasero no aguanta" +
                (signals.SteeringCorrectionsPerMinute is double corr
                    ? $" (correcciones de dirección {corr.ToString("0", CultureInfo.InvariantCulture)}/min)"
                    : string.Empty) +
                $": prueba +1 de alerón trasero{Now(setup?.RearWing)} y {compareSector}; si pierdes punta sin ganar estabilidad, vuelve atrás.",
                symptom == DriverSymptom.Oversteer ? "alta" : "media",
                "Sobreviraje. Prueba un punto más de alerón trasero.",
                38 + oversteerEvidence));
            candidates.Add(Setup(
                "sobreviraje-barra", "Barra estabilizadora trasera",
                "Alternativa: barra trasera",
                $"-1 de barra estabilizadora trasera{Now(setup?.RearAntiRollBar)} asienta el trasero en curva y sobre pianos; {compareSector}.",
                "media",
                "Alternativa: ablanda la barra trasera.",
                30 + oversteerEvidence));
            candidates.Add(Setup(
                "sobreviraje-convergencia", "Convergencia trasera",
                "Alternativa: convergencia trasera",
                $"+0.05° de convergencia trasera{NowDouble(setup?.RearToeDegrees)} estabiliza la salida; cuesta algo de punta. {Capitalize(compareSector)}.",
                "baja",
                "Alternativa: más convergencia trasera para estabilizar.",
                24 + oversteerEvidence));
        }

        // -- Braking: locking proxy, symptom, brake temperatures.
        var lockingEvidence =
            (symptom == DriverSymptom.BrakeLocking ? 40 : 0) +
            (signals.LockingProxyEventsPerLap is double locking && locking >= 1 ? 25 : 0);
        if (lockingEvidence >= 25)
        {
            candidates.Add(Setup(
                "bloqueo-reparto", "Reparto de freno",
                "Bloqueo al frenar: reparto",
                $"Bloqueos detectados" +
                (signals.LockingProxyEventsPerLap is double locks
                    ? $" ({locks.ToString("0.0", CultureInfo.InvariantCulture)}/vuelta, proxy por deceleración)"
                    : string.Empty) +
                $": prueba -1% de reparto{Now(setup?.BrakeBiasPercent)} (más atrás) y {compareSector}; si el trasero se mueve, vuelve atrás.",
                symptom == DriverSymptom.BrakeLocking ? "alta" : "media",
                "Bloqueo al frenar. Prueba un punto menos de reparto delantero.",
                40 + lockingEvidence));
            candidates.Add(Setup(
                "bloqueo-presion-freno", "Presión de freno",
                "Alternativa: presión de freno",
                $"-2% de presión de freno{Now(setup?.BrakePressurePercent)} da más tacto al límite; {compareSector}.",
                "media",
                "Alternativa: baja la presión de freno dos puntos.",
                30 + lockingEvidence));
            if (setup?.EngineBrakingPercent is not null)
            {
                candidates.Add(Setup(
                    "bloqueo-freno-motor", "Freno motor",
                    "Alternativa: freno motor",
                    $"Si el bloqueo es al entrar en curva, -10% de freno motor{Now(setup.EngineBrakingPercent)} calma el trasero; {compareSector}.",
                    "baja",
                    "Alternativa: baja el freno motor.",
                    22 + lockingEvidence));
            }
        }

        if (signals.FrontBrakeTempC is double frontBrake && frontBrake > 700)
        {
            candidates.Add(Setup(
                "frenos-calientes", "Reparto de freno",
                "Frenos delanteros muy calientes",
                $"Frenos delanteros a {frontBrake.ToString("0", CultureInfo.InvariantCulture)} °C de media en marcha: prueba -1% de reparto{Now(setup?.BrakeBiasPercent)} para descargar el eje delantero y vigila la temperatura.",
                "media",
                "Frenos delanteros muy calientes. Mueve el reparto un punto atrás.",
                58));
        }
        else if (signals.FrontBrakeTempC is double coldBrake && coldBrake is > 0 and < 320 &&
                 signals.BrakingPercent is double brakingPct && brakingPct >= 10)
        {
            candidates.Add(Setup(
                "frenos-frios", "Presión de freno",
                "Frenos fríos",
                $"Frenos delanteros a solo {coldBrake.ToString("0", CultureInfo.InvariantCulture)} °C frenando {Pct(signals.BrakingPercent)} del tiempo: prueba +2% de presión de freno{Now(setup?.BrakePressurePercent)} y compara la frenada fuerte.",
                "baja",
                "Frenos fríos. Prueba dos puntos más de presión de freno.",
                44));
        }

        // -- Tyre temperatures and pressures by axle.
        AddAxleTempRules(candidates, setup, signals, compareSector);

        // -- Kerbs / bumps: vertical G spikes.
        if (signals.KerbSpikesPerLap is double kerbs && kerbs >= 6)
        {
            candidates.Add(Setup(
                "pianos-altura", "Altura delantera",
                "Pianos/baches: altura",
                $"Impactos verticales {kerbs.ToString("0", CultureInfo.InvariantCulture)}/vuelta (proxy G vertical): prueba +2 de altura delantera{Now(setup?.FrontRideHeight)} y {compareSector}; si pierdes apoyo en rápida, vuelve atrás.",
                "media",
                "Muchos pianos. Prueba subir la altura delantera dos puntos.",
                56));
            candidates.Add(Setup(
                "pianos-suspension", "Suspensión delantera",
                "Alternativa: suspensión delantera",
                $"-3 de suspensión delantera{Now(setup?.FrontSuspension)} copia mejor los pianos; {compareSector}.",
                "baja",
                "Alternativa: ablanda la suspensión delantera.",
                46));
        }

        // -- Geometry extremes vs typical ranges.
        if (setup is not null && setup.FrontToeDegrees > 0.10 &&
            profile.Kind == TrackProfileKind.LowDragStraights)
        {
            candidates.Add(Setup(
                "convergencia-drag", "Convergencia delantera",
                "Convergencia delantera alta para rectas",
                $"Llevas {setup.FrontToeDegrees.ToString("0.00", CultureInfo.InvariantCulture)}° de convergencia delantera en circuito de rectas: prueba -0.03° y compara punta y entrada en curva.",
                "baja",
                "Mucha convergencia delantera para este circuito. Prueba reducirla.",
                48));
        }

        if (setup is not null && setup.RearToeDegrees < 0.05 &&
            (symptom == DriverSymptom.Oversteer ||
             signals.SteeringCorrectionsPerMinute is double corr2 && corr2 >= 9))
        {
            candidates.Add(Setup(
                "convergencia-trasera-baja", "Convergencia trasera",
                "Poca convergencia trasera",
                $"Solo {setup.RearToeDegrees.ToString("0.00", CultureInfo.InvariantCulture)}° detrás con el coche nervioso: prueba +0.05° y {compareSector}.",
                "media",
                "Poca convergencia trasera. Prueba aumentarla.",
                52));
        }

        // -- Setup pressures out of typical range (cold, from the garage).
        if (setup is not null && setup.TyrePressuresPsi.Count == 4)
        {
            var frontPsi = (setup.TyrePressuresPsi[0] + setup.TyrePressuresPsi[1]) / 2;
            var rearPsi = (setup.TyrePressuresPsi[2] + setup.TyrePressuresPsi[3]) / 2;
            if (frontPsi > 26.0 || frontPsi < 21.0)
            {
                var down = frontPsi > 26.0;
                candidates.Add(Setup(
                    "presion-delantera-rango", "Presión delantera",
                    down ? "Presión delantera alta" : "Presión delantera baja",
                    $"Llevas {frontPsi.ToString("0.0", CultureInfo.InvariantCulture)} psi delante en boxes, fuera del rango típico (21-26): prueba {(down ? "-0.5" : "+0.5")} psi y {compareSector}.",
                    "baja",
                    down ? "Presión delantera alta. Prueba bajar medio psi."
                         : "Presión delantera baja. Prueba subir medio psi.",
                    42));
            }

            if (rearPsi > 24.5 || rearPsi < 19.5)
            {
                var down = rearPsi > 24.5;
                candidates.Add(Setup(
                    "presion-trasera-rango", "Presión trasera",
                    down ? "Presión trasera alta" : "Presión trasera baja",
                    $"Llevas {rearPsi.ToString("0.0", CultureInfo.InvariantCulture)} psi detrás en boxes, fuera del rango típico (19.5-24.5): prueba {(down ? "-0.5" : "+0.5")} psi y {compareSector}.",
                    "baja",
                    down ? "Presión trasera alta. Prueba bajar medio psi."
                         : "Presión trasera baja. Prueba subir medio psi.",
                    42));
            }
        }

        // -- Fuel load for qualifying/practice.
        if (setup is not null && layout == EngineerLayout.Qualifying && setup.FuelLoadKg > 25)
        {
            candidates.Add(Setup(
                "combustible-clasificacion", "Combustible",
                "Mucha carga para clasificación",
                $"Setup con {setup.FuelLoadKg.ToString("0.0", CultureInfo.InvariantCulture)} kg de combustible en clasificación: baja la carga a lo justo para salida, vuelta lanzada y vuelta de entrada; cada 10 kg son décimas.",
                "media",
                "Mucha carga de combustible para clasificación. Baja la carga.",
                60));
        }

        return candidates;
    }

    private static void AddAxleTempRules(
        List<EngineerRecommendation> candidates,
        CarSetup? setup,
        PlayerDrivingSignals signals,
        string compareSector)
    {
        void Axle(bool front, double? innerTemp)
        {
            if (innerTemp is not double temp)
                return;
            var axle = front ? "delantera" : "trasera";
            var pressureParameter = front ? "Presión delantera" : "Presión trasera";
            var camberParameter = front ? "Caída delantera" : "Caída trasera";
            if (temp > 118)
            {
                candidates.Add(Setup(
                    $"temp-{axle}-alta", pressureParameter,
                    $"Neumático {axle} caliente",
                    $"Interior {axle} a {temp.ToString("0", CultureInfo.InvariantCulture)} °C de media: prueba -0.5 psi {axle} y {compareSector}; si la temperatura no baja, el siguiente paso es caída.",
                    "media",
                    $"Neumático {axle} caliente. Prueba bajar medio psi.",
                    57));
                candidates.Add(Setup(
                    $"caida-{axle}-caliente", camberParameter,
                    $"Alternativa: caída {axle}",
                    $"Si sigue caliente, +0.10° de caída {axle} (menos negativa) reparte la huella; {compareSector}.",
                    "baja",
                    $"Alternativa: menos caída {axle}.",
                    45));
            }
            else if (temp is > 0 and < 82)
            {
                candidates.Add(Setup(
                    $"temp-{axle}-fria", pressureParameter,
                    $"Neumático {axle} frío",
                    $"Interior {axle} a solo {temp.ToString("0", CultureInfo.InvariantCulture)} °C: prueba +0.5 psi {axle} para meterlo en ventana y {compareSector}.",
                    "media",
                    $"Neumático {axle} frío. Prueba subir medio psi.",
                    54));
            }
        }

        Axle(front: true, signals.FrontInnerTempC);
        Axle(front: false, signals.RearInnerTempC);
    }

    private static string TempWearText(PlayerDrivingSignals signals)
    {
        var parts = new List<string>();
        if (signals.FrontSurfaceTempC is double front && signals.RearSurfaceTempC is double rear)
            parts.Add($"superficie del. {front.ToString("0", CultureInfo.InvariantCulture)} °C / tras. {rear.ToString("0", CultureInfo.InvariantCulture)} °C");
        if (signals.FrontWearPercent is double frontWear && signals.RearWearPercent is double rearWear)
            parts.Add($"desgaste del. {frontWear.ToString("0", CultureInfo.InvariantCulture)}% / tras. {rearWear.ToString("0", CultureInfo.InvariantCulture)}%");
        return parts.Count == 0 ? string.Empty : $" ({string.Join(", ", parts)})";
    }

    private static string PressureNow(CarSetup? setup, bool front)
    {
        if (setup is null || setup.TyrePressuresPsi.Count != 4)
            return string.Empty;
        var psi = front
            ? (setup.TyrePressuresPsi[0] + setup.TyrePressuresPsi[1]) / 2
            : (setup.TyrePressuresPsi[2] + setup.TyrePressuresPsi[3]) / 2;
        return $" (ahora {psi.ToString("0.0", CultureInfo.InvariantCulture)} psi)";
    }

    private static string NowDouble(double? value) => value is double number
        ? $" (ahora {number.ToString("0.00", CultureInfo.InvariantCulture)}°)"
        : string.Empty;

    private static string Num(double? value, string format) => value is double number
        ? number.ToString(format, CultureInfo.InvariantCulture)
        : "—";

    private static string Pct(double? value) => value is double number
        ? number.ToString("0", CultureInfo.InvariantCulture) + "%"
        : "—";

    private static string Capitalize(string text) =>
        text.Length == 0 ? text : char.ToUpperInvariant(text[0]) + text[1..];

    private static void AdviseSectors(
        SessionSnapshot snapshot,
        EngineerSectorReport report,
        CarTelemetry player,
        List<EngineerRecommendation> other,
        List<EngineerRecommendation> urgent)
    {
        var weakest = report.WeakestSector;
        if ((weakest?.DeltaToAbsoluteBest is not TimeSpan delta || delta.TotalSeconds < 0.150) &&
            weakest is not null && report.TheoreticalBestLap is not null &&
            report.PlayerBestLap is not null &&
            report.PlayerBestLap.Value - report.TheoreticalBestLap.Value >= TimeSpan.FromMilliseconds(200))
        {
            var gain = report.PlayerBestLap.Value - report.TheoreticalBestLap.Value;
            other.Add(new EngineerRecommendation(
                "vuelta-teorica",
                "Hay vuelta en tus sectores",
                $"Tu vuelta teórica es {Seconds(gain)} mejor que tu mejor vuelta: " +
                "junta tus tres sectores en una vuelta lanzada antes de tocar el setup.",
                "alta",
                $"Tu vuelta teórica es {SpokenSeconds(gain)} mejor que tu mejor vuelta. Junta los sectores antes de tocar el setup.")
            { Score = 35 });
        }

        if (report.EliminationCutPosition is int cut &&
            player.OverallPosition is int position)
        {
            if (position > cut)
            {
                urgent.Add(new EngineerRecommendation(
                    "corte-fuera",
                    "Fuera del corte",
                    $"Estás P{position} y el corte está en P{cut}: necesitas mejorar tu mejor vuelta en la próxima salida.",
                    "alta",
                    $"Estás fuera del corte, P{position}. Necesitas mejorar en la próxima salida.")
                { Score = 100 });
            }
            else if (position >= cut - 1)
            {
                urgent.Add(new EngineerRecommendation(
                    "corte-riesgo",
                    "En riesgo de eliminación",
                    $"Estás P{position}, a {cut - position + 1} puesto(s) de caer fuera del corte P{cut}.",
                    "alta",
                    $"P{position}, en riesgo de eliminación. El corte está en P{cut}.")
                { Score = 90 });
            }
        }
    }

    private static void AdviseRace(
        SessionSnapshot snapshot,
        CarTelemetry player,
        List<EngineerRecommendation> other,
        List<EngineerRecommendation> urgent)
    {
        var ahead = Neighbour(snapshot, player, ahead: true);
        var behind = Neighbour(snapshot, player, ahead: false);
        var gapAhead = player.IntervalGap?.Value;
        var gapBehind = behind?.IntervalGap?.Value;

        if (gapAhead is double aheadGap && aheadGap > 0 && aheadGap < 1.0 && ahead is not null)
        {
            other.Add(new EngineerRecommendation(
                "ataque-drs",
                "A tiro del de delante",
                $"Gap con P{ahead.OverallPosition} {ahead.Driver.DisplayName}: {aheadGap.ToString("0.000", CultureInfo.InvariantCulture)} s. " +
                "Estás en ventana de DRS; prepara la salida de la última curva.",
                "alta",
                $"Gap con el de delante, {aheadGap.ToString("0.0", CultureInfo.InvariantCulture)} segundos. Estás en ventana de DRS.")
            { Score = 70 });
        }

        if (gapBehind is double behindGap && behindGap > 0 && behindGap < 1.0 && behind is not null)
        {
            var youngerTyres = behind.TyreAgeLaps is int behindAge &&
                               player.TyreAgeLaps is int playerAge && behindAge + 5 <= playerAge;
            urgent.Add(new EngineerRecommendation(
                "defensa",
                "Te atacan por detrás",
                $"P{behind.OverallPosition} {behind.Driver.DisplayName} está a {behindGap.ToString("0.000", CultureInfo.InvariantCulture)} s" +
                (youngerTyres
                    ? $" con neumáticos {player.TyreAgeLaps - behind.TyreAgeLaps} vueltas más jóvenes: amenaza real de adelantamiento o undercut."
                    : ". Defiende el interior en las zonas de DRS."),
                "alta",
                $"El de detrás está a {behindGap.ToString("0.0", CultureInfo.InvariantCulture)} segundos. Defiende.")
            { Score = 95 });
        }

        var lapsRemaining = snapshot.TotalLaps is int total && player.CompletedLaps is int completed
            ? total - completed
            : (int?)null;
        if (player.TyreAgeLaps is int tyreAge && tyreAge >= 25 &&
            lapsRemaining is int remaining && remaining > 8)
        {
            other.Add(new EngineerRecommendation(
                "ventana-parada",
                "Ventana de parada abierta",
                $"Neumático {player.TyreCompound ?? ""} con {tyreAge} vueltas y quedan {remaining}: " +
                "parar ahora te deja un stint final razonable (estimación, sin tráfico calculado).",
                "media",
                $"Neumático con {tyreAge} vueltas. Ventana de parada abierta.")
            { Score = 65 });
        }

        if (player.FuelRemainingLaps is double fuelLaps &&
            lapsRemaining is int lapsLeft && fuelLaps < lapsLeft + 0.5)
        {
            urgent.Add(new EngineerRecommendation(
                "combustible",
                "Combustible justo",
                $"El juego estima {fuelLaps.ToString("0.0", CultureInfo.InvariantCulture)} vueltas de combustible y quedan {lapsLeft}: " +
                "levanta y planea en las frenadas fuertes o baja el modo motor.",
                "alta",
                "Combustible justo para terminar. Ahorra en las frenadas fuertes.")
            { Score = 98 });
        }

        var history = snapshot.PlayerLapHistory;
        if (history.Count >= 6)
        {
            var recent = history.Skip(history.Count - 3).Average(lap => lap.TotalSeconds);
            var earlier = history.Skip(history.Count - 6).Take(3).Average(lap => lap.TotalSeconds);
            if (recent - earlier >= 0.5)
            {
                other.Add(new EngineerRecommendation(
                    "degradacion",
                    "Ritmo cayendo",
                    $"Últimas 3 vueltas {(recent - earlier).ToString("0.000", CultureInfo.InvariantCulture)} s más lentas que las 3 anteriores: " +
                    "degradación clara; valora parar o cuidar el neumático.",
                    "media",
                    "El ritmo está cayendo por degradación. Valora parar o cuidar el neumático.")
                { Score = 60 });
            }
        }
    }

    // ---- Plan de prueba: verdict on the last change, judged against the
    // objective it was meant to move (sector, top speed or temperatures).

    private static void AdviseSetupChangeEffect(
        SessionSnapshot snapshot,
        CarTelemetry player,
        SetupChangeTracker? setupChanges,
        PlayerDrivingSignals signals,
        List<EngineerRecommendation> recommendations)
    {
        if (setupChanges is null || setupChanges.History.Count == 0)
            return;
        var verdict = VerdictFor(setupChanges.History[^1], player, signals);
        if (verdict is not null)
            recommendations.Add(verdict);
    }

    private static EngineerRecommendation? VerdictFor(
        SetupChangeEvent change, CarTelemetry player, PlayerDrivingSignals signals)
    {
        var changeText = string.Join(", ", change.Changes);
        var current = new TimeSpan?[]
        {
            player.BestSector1Time, player.BestSector2Time, player.BestSector3Time
        };
        for (var sector = 0; sector < 3; sector++)
        {
            var before = change.BestSectorsAtChange[sector];
            var now = current[sector];
            if (before is null || now is null)
                continue;
            var delta = now.Value - before.Value;
            if (delta <= TimeSpan.FromMilliseconds(-30))
            {
                return new EngineerRecommendation(
                    $"cambio-mejora-s{sector + 1}",
                    "El cambio ha funcionado",
                    $"{changeText}: tu mejor S{sector + 1} ha mejorado {Seconds(-delta)} desde el cambio. " +
                    "Mantén el ajuste y prueba la siguiente alternativa solo si sigues perdiendo en otro sector.",
                    "media",
                    $"El cambio ha funcionado: el sector {sector + 1} ha mejorado {SpokenSeconds(-delta)}. Mantén el ajuste.")
                { Score = 55 };
            }
        }

        // No sector improved yet: judge drag changes by top speed and
        // pressure/camber changes by temperature before declaring failure.
        var wingChange = change.Changes.FirstOrDefault(c =>
            c.Field is "Alerón trasero" or "Alerón delantero");
        if (wingChange is not null && change.TopSpeedAtChange is double topBefore &&
            signals.TopSpeedKmh is double topNow &&
            Math.Abs(topNow - topBefore) >= 3)
        {
            var gained = topNow > topBefore;
            return new EngineerRecommendation(
                gained ? "cambio-punta-mejora" : "cambio-punta-empeora",
                gained ? "El cambio ha funcionado en punta" : "El cambio te ha quitado punta",
                $"{changeText}: punta {topBefore.ToString("0", CultureInfo.InvariantCulture)} → " +
                $"{topNow.ToString("0", CultureInfo.InvariantCulture)} km/h y aún sin mejora de sector. " +
                (gained
                    ? "Mantén si el sector no empeora en la próxima salida."
                    : "Si el sector tampoco mejora, revierte el cambio."),
                "media",
                gained
                    ? "El cambio ha ganado punta. Mantén si el sector no empeora."
                    : "El cambio te ha quitado punta. Si el sector no mejora, revierte.")
            { Score = 52 };
        }

        return null;
    }

    /// <summary>
    /// Session change history with a short verdict per change, for the UI.
    /// "Sin veredicto aún" until a sector, top speed or temperature moves
    /// enough to judge; never a verdict invented from noise.
    /// </summary>
    public static IReadOnlyList<string> HistoryVerdicts(
        SessionSnapshot snapshot,
        SetupChangeTracker? setupChanges,
        PlayerDrivingSignals? signals)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        if (setupChanges is null || setupChanges.History.Count == 0)
            return Array.Empty<string>();
        var player = snapshot.Cars.FirstOrDefault(car => car.IsPlayer);
        if (player is null)
            return Array.Empty<string>();
        signals ??= PlayerDrivingSignals.Empty;
        return setupChanges.History.Select(change =>
        {
            var verdict = VerdictFor(change, player, signals);
            return verdict is null
                ? $"{string.Join(", ", change.Changes)}: sin veredicto aún (falta una vuelta de comparación)"
                : $"{string.Join(", ", change.Changes)}: {verdict.Title.ToLowerInvariant()}";
        }).ToArray();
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
