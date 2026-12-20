using System;
using System.Collections.Generic;
using System.Linq;
using TReS.Domain;

namespace TReS.Adapters.EVO;

public static class EvoSnapshotEnricher
{
    public static SessionSnapshot ToSnapshot(EvoServerLogSnapshot log)
    {
        var cars = log.Cars.Select(car => new CarTelemetry(
            new DriverIdentity(
                $"evo-driver:{car.CarId}",
                car.DriverName,
                car.CarModel,
                null,
                null,
                null),
            car.OverallPosition,
            null,
            car.CompletedLaps,
            car.LastLap,
            car.BestLap,
            null,
            null,
            null,
            null,
            null)
        {
            ParticipantId = $"evo:{car.CarId}",
            Gap = car.Gap,
            LeaderGap = car.Gap,
            IntervalGap = car.IntervalGap,
            LastUpdatedAt = car.LastUpdatedAt
        }).ToArray();

        return new SessionSnapshot("assetto_corsa_evo", null, null, log.SourceTimestamp, cars)
        {
            SessionId = log.SessionId,
            Phase = log.Phase,
            IsProvisional = log.IsProvisional
        };
    }

    public static SessionSnapshot Merge(SessionSnapshot graphics, EvoServerLogSnapshot log)
    {
        ArgumentNullException.ThrowIfNull(graphics);
        ArgumentNullException.ThrowIfNull(log);

        var logCars = log.Cars.ToDictionary(
            car => EvoServerLogParser.NormalizeCarId(car.CarId),
            StringComparer.OrdinalIgnoreCase);

        var merged = graphics.Cars.Select(car =>
        {
            var participant = car.ParticipantId ?? string.Empty;
            var id = participant.StartsWith("evo:", StringComparison.OrdinalIgnoreCase)
                ? participant[4..]
                : string.Empty;
            id = EvoServerLogParser.NormalizeCarId(id);
            var timingOrder = log.Phase is SessionPhase.Practice or SessionPhase.Qualifying or SessionPhase.TimeAttack;
            if (id.Length == 0 || !logCars.TryGetValue(id, out var entry))
                return timingOrder
                    ? car with { OverallPosition = null, Gap = null, LeaderGap = null, IntervalGap = null }
                    : car;

            var driver = car.Driver with
            {
                DisplayName = entry.DriverName,
                CarModel = entry.CarModel ?? car.Driver.CarModel
            };

            return car with
            {
                Driver = driver,
                OverallPosition = timingOrder ? entry.OverallPosition : entry.OverallPosition ?? car.OverallPosition,
                CompletedLaps = entry.CompletedLaps,
                LastLap = entry.LastLap ?? car.LastLap,
                BestLap = entry.BestLap ?? car.BestLap,
                Gap = timingOrder ? entry.Gap : entry.Gap ?? car.Gap,
                LeaderGap = timingOrder ? entry.Gap : entry.Gap ?? car.LeaderGap,
                // The player's native interval from shared memory wins over the
                // log-derived one; other cars take the log interval when present.
                IntervalGap = car.IntervalGap ?? entry.IntervalGap,
                LastUpdatedAt = entry.LastUpdatedAt
            };
        }).ToArray();

        return graphics with
        {
            Cars = merged,
            Phase = log.Phase != SessionPhase.Unknown ? log.Phase : graphics.Phase,
            IsProvisional = log.IsProvisional
        };
    }
}
