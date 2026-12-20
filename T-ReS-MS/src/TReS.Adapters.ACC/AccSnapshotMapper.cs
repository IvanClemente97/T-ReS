using System;
using System.Collections.Generic;
using System.Linq;
using TReS.Domain;

namespace TReS.Adapters.ACC;

public sealed record AccCarSample(AccRealtimeCarUpdate Update, DateTimeOffset ReceivedAt);

public static class AccSnapshotMapper
{
    public static bool TryCreateSnapshot(
        AccTrackData? track,
        AccRealtimeUpdate session,
        IReadOnlyDictionary<ushort, AccEntryListCar> entries,
        IReadOnlyDictionary<ushort, AccCarSample> samples,
        DateTimeOffset now,
        TimeSpan maximumAge,
        out SessionSnapshot? snapshot)
    {
        ArgumentNullException.ThrowIfNull(session);
        ArgumentNullException.ThrowIfNull(entries);
        ArgumentNullException.ThrowIfNull(samples);
        snapshot = null;

        if (maximumAge <= TimeSpan.Zero || entries.Count == 0)
            return false;

        var cars = new List<CarTelemetry>(entries.Count);
        var oldestSample = DateTimeOffset.MaxValue;

        foreach (var pair in entries)
        {
            if (!samples.TryGetValue(pair.Key, out var sample))
                return false;

            var age = now - sample.ReceivedAt;
            if (age < TimeSpan.Zero || age > maximumAge)
                return false;

            oldestSample = sample.ReceivedAt < oldestSample ? sample.ReceivedAt : oldestSample;
            var entry = pair.Value;
            var update = sample.Update;
            var driver = entry.Drivers.FirstOrDefault(d => d.DriverIndex == update.DriverIndex);
            var driverName = driver is null
                ? entry.DisplayName
                : !string.IsNullOrWhiteSpace(driver.Nickname)
                    ? driver.Nickname
                    : string.Join(" ", new[] { driver.FirstName, driver.LastName }.Where(s => !string.IsNullOrWhiteSpace(s)));

            if (string.IsNullOrWhiteSpace(driverName))
                driverName = $"Car {entry.RaceNumber}";

            var carModel = !string.IsNullOrWhiteSpace(entry.TeamCarName)
                ? entry.TeamCarName
                : entry.DisplayName;
            var vehicleClass = CupCategoryName(entry.CupCategory);

            TelemetryPosition? position = null;
            if (float.IsFinite(update.WorldPositionX) && float.IsFinite(update.WorldPositionY))
            {
                position = new TelemetryPosition(PositionKind.TrackLocal2D,
                    update.WorldPositionX, update.WorldPositionY, null, null,
                    DistanceUnit.Meter, "ACC-world-XY");
            }
            else if (float.IsFinite(update.SplinePosition) && update.SplinePosition is >= 0 and <= 1)
            {
                position = new TelemetryPosition(PositionKind.TrackProgress,
                    null, null, null, update.SplinePosition, null, "ACC-spline");
            }

            var bestLap = update.BestSessionLap.CarIndex == update.CarIndex &&
                          update.BestSessionLap.IsValidForBest
                ? ToLapTime(update.BestSessionLap)
                : null;
            var lastLap = !update.LastLap.IsInvalid && !update.LastLap.IsOutLap && !update.LastLap.IsInLap
                ? ToLapTime(update.LastLap)
                : null;

            cars.Add(new CarTelemetry(
                new DriverIdentity(
                    $"acc-driver:{update.DriverIndex}",
                    driverName,
                    carModel,
                    null,
                    entry.TeamName,
                    vehicleClass),
                update.OverallPosition > 0 ? update.OverallPosition : null,
                update.ClassPosition > 0 ? update.ClassPosition : null,
                update.CompletedLaps,
                lastLap,
                bestLap,
                null,
                null,
                null,
                null,
                null)
            {
                ParticipantId = $"acc-car:{update.CarIndex}",
                RaceNumber = entry.RaceNumber,
                IsPlayer = session.FocusedCarIndex == update.CarIndex,
                Position = position,
                WorldPosition = position?.Kind == PositionKind.TrackLocal2D ? position : null,
                LapProgress = float.IsFinite(update.SplinePosition) &&
                        update.SplinePosition is >= 0 and <= 1
                    ? update.SplinePosition
                    : null
                // ACC Broadcasting gives no leader/interval gap (only delta to
                // own best lap); both gap columns stay empty rather than
                // inventing values from spline position.
            });
        }

        var phase = MapSessionPhase(session.SessionType, session.Phase);
        snapshot = new SessionSnapshot("acc", track?.TrackName, null, oldestSample, cars)
        {
            SessionId = $"{session.EventIndex}:{session.SessionIndex}",
            TrackId = track?.TrackId.ToString(),
            Phase = phase
        };
        return true;
    }

    private static TimeSpan? ToLapTime(AccLapInfo lap) =>
        lap.LapTimeMilliseconds is > 0 and < int.MaxValue
            ? TimeSpan.FromMilliseconds(lap.LapTimeMilliseconds.Value)
            : null;

    private static string CupCategoryName(byte category) => category switch
    {
        0 => "Overall/Pro",
        1 => "ProAm",
        2 => "Am",
        3 => "Silver",
        4 => "National",
        _ => $"Unknown ({category})"
    };

    private static SessionPhase MapSessionPhase(byte sessionType, byte phase)
    {
        if (phase is >= 6 and <= 8)
            return SessionPhase.Finished;

        return sessionType switch
        {
            0 => SessionPhase.Practice,
            4 or 9 or 13 => SessionPhase.Qualifying,
            10 => SessionPhase.Race,
            11 or 12 => SessionPhase.Hotlap,
            _ => SessionPhase.Unknown
        };
    }
}
