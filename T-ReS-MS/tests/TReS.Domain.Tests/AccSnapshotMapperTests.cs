using System;
using System.Collections.Generic;
using TReS.Adapters.ACC;
using TReS.Domain;
using Xunit;

namespace TReS.Domain.Tests;

public sealed class AccSnapshotMapperTests
{
    [Fact]
    public void Maps_entry_list_and_realtime_update_without_inventing_gap_or_manufacturer()
    {
        var entry = new AccEntryListCar(7, 12, "Team One", 42, "BMW M4 GT3", "Team One #42", 3,
            new[] { new AccDriverInfo(9, "First", "Last", "Nick", "NCK", 2) });
        var session = Session();
        var update = Update() with
        {
            WorldPositionX = 10,
            WorldPositionY = 20,
            OverallPosition = 3,
            ClassPosition = 1,
            SplinePosition = 0.75f,
            CompletedLaps = 12,
            BestSessionLap = Lap(120000, 7, 9, validForBest: true),
            LastLap = Lap(121000, 7, 9)
        };
        var entries = new Dictionary<ushort, AccEntryListCar> { [7] = entry };
        var samples = new Dictionary<ushort, AccCarSample>
        {
            [7] = new(update, DateTimeOffset.UtcNow)
        };

        Assert.True(AccSnapshotMapper.TryCreateSnapshot(null, session, entries, samples,
            DateTimeOffset.UtcNow, TimeSpan.FromSeconds(2), out var snapshot));

        var car = Assert.Single(snapshot!.Cars);
        Assert.Equal("Nick", car.Driver.DisplayName);
        Assert.Equal("BMW M4 GT3", car.Driver.CarModel);
        Assert.Equal(42, car.RaceNumber);
        Assert.Equal("Team One", car.Driver.TeamName);
        Assert.Equal("Silver", car.Driver.VehicleClass);
        Assert.Null(car.Driver.Manufacturer);
        Assert.Null(car.Gap);
        Assert.Equal(3, car.OverallPosition);
        Assert.Equal(1, car.ClassPosition);
        Assert.Equal(PositionKind.TrackLocal2D, car.Position!.Kind);
        Assert.Equal(TimeSpan.FromMilliseconds(121000), car.LastLap);
        Assert.Equal(TimeSpan.FromMilliseconds(120000), car.BestLap);
    }

    [Fact]
    public void Uses_spline_progress_when_world_position_is_not_finite()
    {
        var entry = new AccEntryListCar(7, 12, "Team", 42, "Car", "Team #42", 0, Array.Empty<AccDriverInfo>());
        var update = Update() with { WorldPositionX = float.NaN, WorldPositionY = float.NaN, SplinePosition = 0.5f };
        var entries = new Dictionary<ushort, AccEntryListCar> { [7] = entry };
        var samples = new Dictionary<ushort, AccCarSample> { [7] = new(update, DateTimeOffset.UtcNow) };

        Assert.True(AccSnapshotMapper.TryCreateSnapshot(null, Session(), entries, samples,
            DateTimeOffset.UtcNow, TimeSpan.FromSeconds(2), out var snapshot));
        Assert.Equal(PositionKind.TrackProgress, Assert.Single(snapshot!.Cars).Position!.Kind);
    }

    [Fact]
    public void Refuses_to_publish_if_any_car_sample_is_stale()
    {
        var entry = new AccEntryListCar(7, 12, "Team", 42, "Car", "Team #42", 0, Array.Empty<AccDriverInfo>());
        var entries = new Dictionary<ushort, AccEntryListCar> { [7] = entry };
        var samples = new Dictionary<ushort, AccCarSample>
        {
            [7] = new(Update(), DateTimeOffset.UtcNow.AddSeconds(-5))
        };

        Assert.False(AccSnapshotMapper.TryCreateSnapshot(null, Session(), entries, samples,
            DateTimeOffset.UtcNow, TimeSpan.FromSeconds(2), out _));
    }

    private static AccRealtimeUpdate Session() =>
        new(1, 2, 10, 5, 120000, 3600000, -1, "", "", "", false,
            1200, 20, 25, 0, 0, 0, Lap(120000, 7, 9));

    private static AccRealtimeCarUpdate Update() =>
        new(7, 9, 1, 1, 2, 0, 1, 240, 1, 1, 1, 0.5f, 4, 0,
            Lap(120000, 7, 9, true), Lap(121000, 7, 9), Lap(60000, 7, 9));

    private static AccLapInfo Lap(int time, ushort car, ushort driver, bool validForBest = false) =>
        new(time, car, driver, new int?[] { 40000, 41000, 42000 }, false, validForBest, false, false);
}
