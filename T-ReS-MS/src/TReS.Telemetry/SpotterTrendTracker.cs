using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using TReS.Domain;

namespace TReS.Telemetry;

/// <summary>
/// Stateful, dynamic spotter/engineer phrases. The wording is templated,
/// but every number is computed live from the snapshot stream: gap
/// regression (closing/opening, seconds per lap and catch projection),
/// recent pace, sector loss with the observed lap-progress zone (never an
/// invented corner name), fuel consumption per lap and tyre-wear rate.
/// Missing inputs produce no trend phrase instead of a made-up value.
/// Deterministic in the snapshot timestamps so synthetic tests can pin it.
/// </summary>
public sealed class SpotterTrendTracker
{
    private sealed record Sample(DateTimeOffset At, double Value, double? Distance);

    private readonly Dictionary<string, List<Sample>> _gapSamples = new(StringComparer.Ordinal);
    private readonly List<Sample> _fuelSamples = new();
    private readonly List<Sample> _wearSamples = new();
    private string? _sessionKey;
    private int? _lastCompletedLaps;
    private int? _lastSector;
    private double? _sector2Start;
    private double? _sector3Start;
    private int _lastSectorLapAnnounced = -1;
    private (double S1, double S2, double S3)? _previousSectors;

    public IReadOnlyList<SpotterAdvice> Observe(SessionSnapshot? snapshot)
    {
        var advice = new List<SpotterAdvice>();
        var player = snapshot?.Cars.FirstOrDefault(c => c.IsPlayer);
        if (snapshot is null || player is null)
            return advice;

        var key = $"{snapshot.SimulatorId}|{snapshot.TrackName}|{snapshot.TrackLayout}";
        if (!string.Equals(key, _sessionKey, StringComparison.Ordinal) ||
            (player.CompletedLaps is int done && _lastCompletedLaps is int previousDone &&
             done < previousDone))
        {
            _gapSamples.Clear();
            _fuelSamples.Clear();
            _wearSamples.Clear();
            _previousSectors = null;
            _lastSectorLapAnnounced = -1;
            if (!string.Equals(key, _sessionKey, StringComparison.Ordinal))
            {
                _sector2Start = null;
                _sector3Start = null;
                _lastSector = null;
            }
            _sessionKey = key;
        }
        _lastCompletedLaps = player.CompletedLaps ?? _lastCompletedLaps;

        ObserveSectorBoundary(player);

        var ordered = snapshot.Cars.Where(c => c.OverallPosition is not null)
            .OrderBy(c => c.OverallPosition).ToList();
        var idx = ordered.FindIndex(c => c.IsPlayer);
        var referenceLapSeconds = ReferenceLapSeconds(snapshot, player);

        if (idx > 0)
        {
            var ahead = ordered[idx - 1];
            if (GapSeconds(player.IntervalGap) is double gap)
                AddGapTrend(advice, snapshot, ahead, gap, isAhead: true, referenceLapSeconds);
            AddRivalPace(advice, snapshot, player, ahead, isAhead: true);
        }
        if (idx >= 0 && idx < ordered.Count - 1)
        {
            var behind = ordered[idx + 1];
            var gap = GapSeconds(behind.IntervalGap);
            if (gap is null && behind.LeaderGap is not null && player.LeaderGap is not null)
                gap = behind.LeaderGap.Value - player.LeaderGap.Value;
            if (gap is double behindGap && behindGap >= 0)
                AddGapTrend(advice, snapshot, behind, behindGap, isAhead: false, referenceLapSeconds);
            AddRivalPace(advice, snapshot, player, behind, isAhead: false);
        }

        AddOwnPace(advice, snapshot, player);
        AddSectorLoss(advice, snapshot, player);
        AddFuelTrend(advice, snapshot, player);
        AddTyreTrend(advice, snapshot, player);
        return advice.OrderByDescending(a => a.Priority).ToList();
    }

    // ---- gap trend ----------------------------------------------------

    private void AddGapTrend(
        List<SpotterAdvice> advice, SessionSnapshot snapshot, CarTelemetry rival,
        double gap, bool isAhead, double? referenceLapSeconds)
    {
        var id = rival.ParticipantId ?? rival.Driver.DriverId;
        var key = $"{(isAhead ? "delante" : "detras")}|{id}";
        var samples = SamplesFor(_gapSamples, key);
        AddSample(samples, snapshot.SourceTimestamp, gap, null,
            minSecondsBetween: 0.75, maxAgeSeconds: 120, maxCount: 180);
        if (!TrySlope(samples, out var slopePerSecond, out var spanSeconds) || spanSeconds < 8)
            return;

        var perLap = referenceLapSeconds is double lap ? slopePerSecond * lap : (double?)null;
        var rate = perLap ?? slopePerSecond * 60;
        var rateUnit = perLap is not null ? "por vuelta" : "por minuto";
        var meaningful = Math.Abs(rate) >= (perLap is not null ? 0.08 : 0.10);
        var name = rival.Driver.DisplayName;
        var classText = MulticlassTower.NormalizeClass(rival.Driver.VehicleClass) is { } cls
            ? $" ({cls}{(rival.ClassPosition is int cp ? $" P{cp}" : string.Empty)})"
            : string.Empty;
        var variant = Variant(snapshot.SourceTimestamp, key);

        string text;
        var priority = 1;
        if (!meaningful)
        {
            if (spanSeconds < 15)
                return;
            text = Pick(variant,
                $"Gap {(isAhead ? "con" : "detrás con")} {name}{classText} estable en {F2(gap)} s.",
                $"{name}{classText} se mantiene a {F2(gap)} s: ni recortas ni pierdes.",
                $"Distancia con {name}{classText} clavada en {F2(gap)} s.");
            priority = 0;
        }
        else if (isAhead && rate < 0)
        {
            var catchLaps = Math.Abs(rate) > 0.03 && perLap is not null
                ? gap / Math.Abs(rate) : (double?)null;
            text = Pick(variant,
                $"Le estás recortando a {name}{classText}: gap {F2(gap)} s, recortas {F1(Math.Abs(rate))} s {rateUnit}.",
                $"Recortas con {name}{classText}: ahora {F2(gap)} s y bajando {F1(Math.Abs(rate))} s {rateUnit}.",
                $"Buen ritmo contra {name}{classText}: {F2(gap)} s, le comes {F1(Math.Abs(rate))} s {rateUnit}.");
            if (catchLaps is double laps && laps <= 20)
                text += $" A este ritmo lo alcanzas en unas {F1(laps)} vueltas (estimación).";
            priority = gap < 3 || Math.Abs(rate) >= 0.3 ? 2 : 1;
        }
        else if (isAhead)
        {
            text = Pick(variant,
                $"{name}{classText} se te escapa: gap {F2(gap)} s, pierdes {F1(rate)} s {rateUnit}.",
                $"Te alejas de {name}{classText}: ahora {F2(gap)} s, +{F1(rate)} s {rateUnit}.",
                $"Ojo con {name}{classText}: el gap crece a {F1(rate)} s {rateUnit}, ya va por {F2(gap)} s.");
            priority = gap < 3 || rate >= 0.3 ? 2 : 1;
        }
        else if (rate < 0)
        {
            var catchLaps = Math.Abs(rate) > 0.03 && perLap is not null
                ? gap / Math.Abs(rate) : (double?)null;
            text = Pick(variant,
                $"{name}{classText} te está recortando: gap {F2(gap)} s, te come {F1(Math.Abs(rate))} s {rateUnit}.",
                $"Se te echa encima {name}{classText}: {F2(gap)} s y bajando {F1(Math.Abs(rate))} s {rateUnit}.",
                $"Defiende el ritmo: {name}{classText} recorta {F1(Math.Abs(rate))} s {rateUnit}, gap {F2(gap)} s.");
            if (catchLaps is double laps && laps <= 20)
                text += $" A este ritmo te alcanza en unas {F1(laps)} vueltas (estimación).";
            priority = gap < 1.0 ? 3 : gap < 3 || Math.Abs(rate) >= 0.3 ? 2 : 1;
        }
        else
        {
            text = Pick(variant,
                $"Lo estás dejando atrás: {name}{classText} a {F2(gap)} s, le sacas {F1(rate)} s {rateUnit}.",
                $"Te alejas de {name}{classText}: gap {F2(gap)} s y creciendo {F1(rate)} s {rateUnit}.",
                $"Buen colchón con {name}{classText}: {F2(gap)} s, +{F1(rate)} s {rateUnit}.");
            priority = gap < 3 || rate >= 0.3 ? 2 : 1;
        }

        advice.Add(new($"tendencia-{(isAhead ? "delante" : "detras")}", text, priority));
    }

    // ---- pace ---------------------------------------------------------

    private static void AddOwnPace(
        List<SpotterAdvice> advice, SessionSnapshot snapshot, CarTelemetry player)
    {
        var laps = ValidLapSeconds(snapshot.PlayerLapHistory);
        if (laps.Count < 3)
            return;
        var recent = laps.TakeLast(Math.Min(5, laps.Count)).ToList();
        var average = recent.Average();
        var spread = recent.Max() - recent.Min();
        var text = $"Tu ritmo: media de {recent.Count} vueltas {Lap(average)}, " +
                   $"dispersión {F1(spread)} s.";
        var priority = 1;
        if (laps.Count >= 6)
        {
            var previous = laps.Take(laps.Count - recent.Count)
                .TakeLast(Math.Min(5, laps.Count - recent.Count)).Average();
            var delta = average - previous;
            if (Math.Abs(delta) >= 0.15)
            {
                text += delta < 0
                    ? $" Estás {F1(Math.Abs(delta))} s por vuelta más rápido que en la tanda anterior."
                    : $" Estás {F1(delta)} s por vuelta más lento que en la tanda anterior.";
                priority = delta >= 0.5 ? 2 : 1;
            }
        }
        advice.Add(new("ritmo", text, priority));
    }

    private static void AddRivalPace(
        List<SpotterAdvice> advice, SessionSnapshot snapshot,
        CarTelemetry player, CarTelemetry rival, bool isAhead)
    {
        var mine = AverageRecent(PlayerLapRecords(snapshot, player));
        var theirs = AverageRecent(PlayerLapRecords(snapshot, rival));
        if (mine is null || theirs is null)
            return;
        var delta = mine.Value - theirs.Value; // >0: rival faster
        if (Math.Abs(delta) < 0.10)
            return;
        var name = rival.Driver.DisplayName;
        var text = isAhead
            ? delta > 0
                ? $"Ritmo: {name} rueda {F1(delta)} s por vuelta más rápido que tú en las últimas vueltas."
                : $"Ritmo: ruedas {F1(Math.Abs(delta))} s por vuelta más rápido que {name}, el de delante."
            : delta > 0
                ? $"Ritmo: {name}, detrás, rueda {F1(delta)} s por vuelta más rápido que tú."
                : $"Ritmo: ruedas {F1(Math.Abs(delta))} s por vuelta más rápido que {name}, el de detrás.";
        advice.Add(new($"ritmo-rival-{(isAhead ? "delante" : "detras")}", text, 1));
    }

    // ---- sector loss with observed zone -------------------------------

    private void ObserveSectorBoundary(CarTelemetry player)
    {
        if (player.CurrentSector is int sector && player.LapProgress is double progress &&
            double.IsFinite(progress) && progress is >= 0 and <= 1)
        {
            if (_lastSector == 1 && sector == 2 && progress is > 0.05 and < 0.95)
                _sector2Start = progress;
            else if (_lastSector == 2 && sector == 3 && progress is > 0.05 and < 0.98)
                _sector3Start = progress;
            _lastSector = sector;
        }
    }

    private void AddSectorLoss(
        List<SpotterAdvice> advice, SessionSnapshot snapshot, CarTelemetry player)
    {
        var records = PlayerLapRecords(snapshot, player);
        var latest = records.Where(r => r.Valid && r.Sector1 is not null &&
                                        r.Sector2 is not null && r.Sector3 is not null)
            .OrderBy(r => r.LapNumber).LastOrDefault();
        (double S1, double S2, double S3)? sectors;
        int lapNumber;
        if (latest is not null)
        {
            sectors = (latest.Sector1!.Value.TotalSeconds,
                       latest.Sector2!.Value.TotalSeconds,
                       latest.Sector3!.Value.TotalSeconds);
            lapNumber = latest.LapNumber;
        }
        else if (player.Sector1Time is not null && player.Sector2Time is not null &&
                 player.Sector3Time is not null && player.CompletedLaps is int completed)
        {
            sectors = (player.Sector1Time.Value.TotalSeconds,
                       player.Sector2Time.Value.TotalSeconds,
                       player.Sector3Time.Value.TotalSeconds);
            lapNumber = completed;
        }
        else
        {
            return;
        }
        if (lapNumber <= _lastSectorLapAnnounced || lapNumber <= 0)
            return;
        _lastSectorLapAnnounced = lapNumber;

        var best = new[]
        {
            player.BestSector1Time?.TotalSeconds,
            player.BestSector2Time?.TotalSeconds,
            player.BestSector3Time?.TotalSeconds
        };
        var values = new[] { sectors.Value.S1, sectors.Value.S2, sectors.Value.S3 };
        var previous = _previousSectors is { } p ? new[] { p.S1, p.S2, p.S3 } : null;
        _previousSectors = sectors.Value;

        var losses = Enumerable.Range(0, 3)
            .Where(i => best[i] is not null)
            .Select(i => (Index: i, Loss: values[i] - best[i]!.Value))
            .ToList();
        if (losses.Count == 0)
            return;
        var worst = losses.OrderByDescending(x => x.Loss).First();
        var zone = ZoneText(worst.Index);
        if (worst.Loss > 0.05)
        {
            var vsPrevious = previous is not null
                ? values[worst.Index] - previous[worst.Index] : (double?)null;
            var text = $"Pierdes {F2(worst.Loss)} s en el sector {worst.Index + 1}{zone} " +
                       $"contra tu mejor sector {worst.Index + 1}.";
            if (vsPrevious is double change && Math.Abs(change) >= 0.05)
                text += change > 0
                    ? $" En ese sector has empeorado {F2(change)} s respecto a la vuelta anterior."
                    : $" Aun así has mejorado {F2(Math.Abs(change))} s ese sector respecto a la vuelta anterior.";
            advice.Add(new("sector-zona", text, worst.Loss >= 0.25 ? 2 : 1));
        }
        else
        {
            var bestGain = losses.OrderBy(x => x.Loss).First();
            advice.Add(new("sector-zona",
                bestGain.Loss < -0.01
                    ? $"Sector {bestGain.Index + 1}{ZoneText(bestGain.Index)}: " +
                      $"{F2(Math.Abs(bestGain.Loss))} s mejor que tu mejor marca. Repite esa zona así."
                    : "Sectores pegados a tu mejor marca: sigue así.",
                1));
        }
    }

    private string ZoneText(int sectorIndex)
    {
        // Zone from sector boundaries actually observed in this session.
        // No corner names: the telemetry does not name corners.
        return sectorIndex switch
        {
            0 when _sector2Start is double s2 =>
                $" (del 0 % al {s2 * 100:0} % de la vuelta)",
            1 when _sector2Start is double s2 && _sector3Start is double s3 && s3 > s2 =>
                $" (del {s2 * 100:0} % al {s3 * 100:0} % de la vuelta)",
            2 when _sector3Start is double s3 =>
                $" (del {s3 * 100:0} % al 100 % de la vuelta)",
            _ => " (zona % de vuelta aún sin calibrar: —)"
        };
    }

    // ---- fuel / tyre trends -------------------------------------------

    private void AddFuelTrend(
        List<SpotterAdvice> advice, SessionSnapshot snapshot, CarTelemetry player)
    {
        var distance = LapDistance(player);
        if (distance is null)
            return;
        double? value = null;
        var unit = string.Empty;
        var directLaps = false;
        if (player.FuelRemainingLaps is double laps && double.IsFinite(laps))
        {
            value = laps; unit = "vueltas"; directLaps = true;
        }
        else if (player.FuelLiters is double liters && double.IsFinite(liters))
        {
            value = liters; unit = "L";
        }
        else if (player.FuelInTankKg is double kg && double.IsFinite(kg))
        {
            value = kg; unit = "kg";
        }
        if (value is null)
            return;
        // Refuel / new stint: consumption history no longer applies.
        if (_fuelSamples.LastOrDefault() is { } lastFuel && value.Value > lastFuel.Value + 0.5)
            _fuelSamples.Clear();
        AddSample(_fuelSamples, snapshot.SourceTimestamp, value.Value, distance,
            minSecondsBetween: 2, maxAgeSeconds: 3600, maxCount: 400);
        if (!TryDistanceSlope(_fuelSamples, out var slopePerLap, out var lapsCovered) ||
            lapsCovered < 0.8 || slopePerLap >= -0.01)
            return;

        var consumption = Math.Abs(slopePerLap);
        var remainingLaps = directLaps ? value.Value : value.Value / consumption;
        var text = directLaps
            ? $"Consumo: el depósito baja {F2(consumption)} vueltas por vuelta; " +
              $"te quedan {F1(value.Value)} vueltas de combustible."
            : $"Consumo medio {F2(consumption)} {unit} por vuelta: " +
              $"con {F1(value.Value)} {unit} llegas unas {F1(remainingLaps)} vueltas (estimación).";
        var priority = remainingLaps < 5 ? 2 : 1;
        if (snapshot.TotalLaps is int total && player.CompletedLaps is int done)
        {
            var raceLeft = Math.Max(0, total - done);
            if (raceLeft > 0 && remainingLaps < raceLeft)
            {
                text += $" Ojo: quedan {raceLeft} vueltas de carrera, te faltan " +
                        $"{F1(raceLeft - remainingLaps)} vueltas de combustible a este consumo.";
                priority = 2;
            }
            else if (raceLeft > 0)
            {
                text += $" Margen de {F1(remainingLaps - raceLeft)} vueltas sobre el final.";
            }
        }
        advice.Add(new("combustible-tendencia", text, priority));
    }

    private void AddTyreTrend(
        List<SpotterAdvice> advice, SessionSnapshot snapshot, CarTelemetry player)
    {
        if (player.TyreWearPercent is not { Count: 4 } wear ||
            wear.Any(w => !double.IsFinite(w)))
            return;
        var distance = LapDistance(player);
        if (distance is null)
            return;
        var worst = wear.Max();
        var wheel = new[] { "delantera izquierda", "delantera derecha",
                            "trasera izquierda", "trasera derecha" }[Array.IndexOf(wear.ToArray(), worst)];
        if (_wearSamples.LastOrDefault() is { } lastWear && worst < lastWear.Value - 2)
            _wearSamples.Clear(); // fresh set
        AddSample(_wearSamples, snapshot.SourceTimestamp, worst, distance,
            minSecondsBetween: 2, maxAgeSeconds: 3600, maxCount: 400);
        if (!TryDistanceSlope(_wearSamples, out var slopePerLap, out var lapsCovered) ||
            lapsCovered < 0.8 || slopePerLap <= 0.05)
            return;
        var text = $"Desgaste: la {wheel} va al {worst:0} % y sube {F1(slopePerLap)} % por vuelta.";
        if (worst < 80)
            text += $" Al 80 % llegarías en unas {F1((80 - worst) / slopePerLap)} vueltas (estimación).";
        advice.Add(new("desgaste", text, worst >= 70 || slopePerLap >= 3 ? 2 : 1));
    }

    // ---- helpers --------------------------------------------------------

    private static double? LapDistance(CarTelemetry player) =>
        player.CompletedLaps is int done
            ? done + Math.Clamp(player.LapProgress ?? 0, 0, 1)
            : null;

    private static double? GapSeconds(GapMeasurement? gap) =>
        gap is { Unit: GapUnit.Seconds, Value: double value } && double.IsFinite(value) && value >= 0
            ? value : null;

    private static IReadOnlyList<LapRecord> PlayerLapRecords(
        SessionSnapshot snapshot, CarTelemetry car)
    {
        if (car.ParticipantId is { } participant &&
            snapshot.LapHistoryByParticipant.TryGetValue(participant, out var byParticipant))
            return byParticipant;
        return snapshot.LapHistoryByParticipant.TryGetValue(car.Driver.DriverId, out var byDriver)
            ? byDriver : Array.Empty<LapRecord>();
    }

    private static List<double> ValidLapSeconds(IReadOnlyList<TimeSpan> history)
    {
        var laps = history.Select(l => l.TotalSeconds)
            .Where(s => double.IsFinite(s) && s > 20).ToList();
        if (laps.Count == 0)
            return laps;
        var best = laps.Min();
        return laps.Where(s => s <= best * 1.2).ToList(); // drop pit/out laps
    }

    private static double? AverageRecent(IReadOnlyList<LapRecord> records)
    {
        var laps = records.Where(r => r.Valid)
            .OrderBy(r => r.LapNumber)
            .Select(r => r.LapTime.TotalSeconds)
            .Where(s => double.IsFinite(s) && s > 20)
            .ToList();
        if (laps.Count < 2)
            return null;
        var best = laps.Min();
        var recent = laps.Where(s => s <= best * 1.2).TakeLast(3).ToList();
        return recent.Count >= 2 ? recent.Average() : null;
    }

    private static double? ReferenceLapSeconds(SessionSnapshot snapshot, CarTelemetry player)
    {
        var laps = ValidLapSeconds(snapshot.PlayerLapHistory).TakeLast(5).OrderBy(s => s).ToList();
        if (laps.Count > 0)
            return laps[laps.Count / 2];
        if (player.LastLap is TimeSpan last && last.TotalSeconds > 20)
            return last.TotalSeconds;
        if (player.BestLap is TimeSpan best && best.TotalSeconds > 20)
            return best.TotalSeconds;
        return null;
    }

    private static List<Sample> SamplesFor(Dictionary<string, List<Sample>> map, string key)
    {
        if (!map.TryGetValue(key, out var samples))
            map[key] = samples = new List<Sample>();
        return samples;
    }

    private static void AddSample(
        List<Sample> samples, DateTimeOffset at, double value, double? distance,
        double minSecondsBetween, double maxAgeSeconds, int maxCount)
    {
        if (samples.LastOrDefault() is { } last)
        {
            if (at < last.At)
                samples.Clear(); // clock/session reset
            else if ((at - last.At).TotalSeconds < minSecondsBetween &&
                     Math.Abs(value - last.Value) < 0.005)
                return;
        }
        samples.Add(new Sample(at, value, distance));
        samples.RemoveAll(s => (at - s.At).TotalSeconds > maxAgeSeconds);
        while (samples.Count > maxCount)
            samples.RemoveAt(0);
    }

    private static bool TrySlope(
        List<Sample> samples, out double slopePerSecond, out double spanSeconds)
    {
        slopePerSecond = 0;
        spanSeconds = samples.Count >= 2
            ? (samples[^1].At - samples[0].At).TotalSeconds : 0;
        if (samples.Count < 4 || spanSeconds <= 0)
            return false;
        var meanX = samples.Average(s => (s.At - samples[0].At).TotalSeconds);
        var meanY = samples.Average(s => s.Value);
        var numerator = samples.Sum(s =>
            ((s.At - samples[0].At).TotalSeconds - meanX) * (s.Value - meanY));
        var denominator = samples.Sum(s =>
            Math.Pow((s.At - samples[0].At).TotalSeconds - meanX, 2));
        if (denominator <= 0)
            return false;
        slopePerSecond = numerator / denominator;
        return double.IsFinite(slopePerSecond);
    }

    private static bool TryDistanceSlope(
        List<Sample> samples, out double slopePerLap, out double lapsCovered)
    {
        slopePerLap = 0;
        var withDistance = samples.Where(s => s.Distance is not null).ToList();
        lapsCovered = withDistance.Count >= 2
            ? withDistance[^1].Distance!.Value - withDistance[0].Distance!.Value : 0;
        if (withDistance.Count < 4 || lapsCovered <= 0)
            return false;
        var meanX = withDistance.Average(s => s.Distance!.Value);
        var meanY = withDistance.Average(s => s.Value);
        var numerator = withDistance.Sum(s => (s.Distance!.Value - meanX) * (s.Value - meanY));
        var denominator = withDistance.Sum(s => Math.Pow(s.Distance!.Value - meanX, 2));
        if (denominator <= 0)
            return false;
        slopePerLap = numerator / denominator;
        return double.IsFinite(slopePerLap);
    }

    private static int Variant(DateTimeOffset at, string key) =>
        (int)(at.ToUnixTimeSeconds() / 30) + Math.Abs(key.GetHashCode(StringComparison.Ordinal) % 3);

    private static string Pick(int variant, params string[] options) =>
        options[Math.Abs(variant) % options.Length];

    private static string F1(double v) =>
        v.ToString("0.0", CultureInfo.InvariantCulture).Replace('.', ',');
    private static string F2(double v) =>
        v.ToString("0.00", CultureInfo.InvariantCulture).Replace('.', ',');
    private static string Lap(double seconds)
    {
        var minutes = (int)(seconds / 60);
        var rest = seconds - minutes * 60;
        return $"{minutes}:{rest.ToString("00.0", CultureInfo.InvariantCulture).Replace('.', ',')}";
    }
}
