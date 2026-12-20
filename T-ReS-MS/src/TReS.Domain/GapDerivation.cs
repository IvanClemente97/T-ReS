using System;
using System.Collections.Generic;
using System.Linq;

namespace TReS.Domain;

/// <summary>
/// Derives the interval to the car ahead from leader gaps, only where that is
/// semantically sound: both cars have a finite time-to-leader gap in seconds,
/// they occupy consecutive overall positions, they are on the same completed
/// lap, and the difference is not negative. Anything else stays empty rather
/// than inventing a delta. Native intervals from the simulator always win.
/// </summary>
public static class GapDerivation
{
    public static IReadOnlyList<CarTelemetry> DeriveIntervals(IReadOnlyList<CarTelemetry> cars)
    {
        ArgumentNullException.ThrowIfNull(cars);

        var byPosition = cars
            .Where(car => car.OverallPosition.HasValue)
            .GroupBy(car => car.OverallPosition!.Value)
            .Where(group => group.Count() == 1)
            .ToDictionary(group => group.Key, group => group.Single());

        return cars.Select(car =>
        {
            if (car.IntervalGap is not null || car.OverallPosition is not int position || position <= 1)
                return car;
            if (!byPosition.TryGetValue(position - 1, out var ahead))
                return car;
            if (car.LeaderGap is not { Kind: GapKind.TimeToLeader, Unit: GapUnit.Seconds } leaderGap ||
                ahead.LeaderGap is not { Kind: GapKind.TimeToLeader, Unit: GapUnit.Seconds } aheadGap)
                return car;
            if (!double.IsFinite(leaderGap.Value) || !double.IsFinite(aheadGap.Value))
                return car;
            if (car.CompletedLaps is null || ahead.CompletedLaps is null ||
                car.CompletedLaps != ahead.CompletedLaps)
                return car;

            var interval = leaderGap.Value - aheadGap.Value;
            if (!double.IsFinite(interval) || interval < 0)
                return car;

            return car with
            {
                IntervalGap = new GapMeasurement(interval, GapKind.TimeToCarAhead, GapUnit.Seconds)
            };
        }).ToArray();
    }
}
