using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using TReS.Adapters.LMU;
using TReS.Domain;
using Xunit;

namespace TReS.Domain.Tests;

/// <summary>
/// Regression for Ivan's LMU Fuji validation: multiclass tower, sector 3,
/// lap-analysis channels and smooth 60 Hz map markers. Synthetic data built
/// from the documented LMU-Socket/ISI semantics, not from the parsers.
/// </summary>
public sealed class LmuFujiRegressionTests
{
    private static CarTelemetry Car(string name, int place, string? vehicleClass, bool player = false) =>
        new(new DriverIdentity(name, name, "Car", null, null, vehicleClass),
            place, null, 10, null, null, null, null, null, null, null)
        { ParticipantId = $"lmu-entry:{place}", IsPlayer = player };

    [Fact]
    public void Multiclass_tower_groups_lmu_classes_with_class_positions()
    {
        var result = MulticlassTower.Categorise(new[]
        {
            Car("Hyper A", 1, "Hypercar"), Car("GT A", 2, "LMGT3"),
            Car("Hyper B", 3, "Hypercar", player: true), Car("GT B", 4, "LMGT3")
        });
        Assert.True(result.IsMulticlass);
        Assert.Equal(new[] { "Hypercar", "LMGT3" }, result.Classes);
        Assert.Equal(new[] { "Hyper A", "Hyper B", "GT A", "GT B" },
            result.Entries.Select(e => e.Car.Driver.DisplayName).ToArray());
        Assert.Equal(2, result.Entries[1].ClassPosition);
        Assert.True(result.Entries[0].IsFirstOfClass);
        Assert.True(result.Entries[2].IsFirstOfClass);
        Assert.Equal("Hypercar", MulticlassTower.ShortLabel("Hypercar"));
    }

    [Fact]
    public void Lmu_socket_fuji_sectors_include_sector3_and_current_sector()
    {
        // Fuji-like lap: S1 31.0, S1+S2 67.0, lap 92.0 => S2 36.0, S3 25.0.
        const string json = """
        {"Type":"ScoringVehicles","mScoringSeq":1,"mChunk":0,"mVehicles":[
          {"mID":7,"mDriverName":"Ivan","mVehicleName":"Porsche 963","mVehicleClass":"Hypercar",
           "mPlace":3,"mTotalLaps":10,"mIsPlayer":true,"mSector":0,
           "mBestSector1":30.0,"mBestSector2":65.0,"mBestLapTime":90.0,
           "mLastSector1":31.0,"mLastSector2":67.0,"mLastLapTime":92.0,
           "mLapDist":4000.0,"mPos":{"x":100.0,"y":0.0,"z":200.0}}]}
        """;
        Assert.True(LmuJsonPacketParser.TryParseScoringChunk(
            Encoding.UTF8.GetBytes(json), out var chunk));
        var session = new LmuSessionInfo("Fuji", 1, 4563, 600, 3600, 10, 5);
        var assembly = new LmuScoringAssembly(1, 1, chunk!.Vehicles);
        Assert.True(LmuSnapshotMapper.TryCreateSnapshot(
            session, assembly, DateTimeOffset.UtcNow, out var snapshot));
        var car = Assert.Single(snapshot!.Cars);
        Assert.Equal("Hypercar", car.Driver.VehicleClass);
        Assert.Equal(3, car.CurrentSector); // mSector 0 = sector 3 in ISI
        Assert.Equal(TimeSpan.FromSeconds(31), car.Sector1Time);
        Assert.Equal(TimeSpan.FromSeconds(36), car.Sector2Time);
        Assert.Equal(TimeSpan.FromSeconds(25), car.Sector3Time);
        Assert.Null(car.BestSector3Time);
    }

    [Fact]
    public void Lmu_socket_telemetry_channels_feed_lap_trace()
    {
        const string json = """
        {"Type":"TelemInfoV01","mVehicles":[
          {"mID":7,"mGear":4,"mUnfilteredThrottle":0.85,"mUnfilteredBrake":0.0,
           "mUnfilteredSteering":-0.25,"mFuel":42.5,"mLocalVel":{"x":50.0,"y":0.0,"z":0.0}}]}
        """;
        Assert.True(LmuJsonPacketParser.TryParseTelemetry(
            Encoding.UTF8.GetBytes(json), out var vehicles));
        var vehicle = Assert.Single(vehicles);
        Assert.Equal(4, vehicle.Gear);
        Assert.Equal(0.85, vehicle.Throttle!.Value, 3);
        Assert.Equal(42.5, vehicle.FuelLiters);
        Assert.Equal(180, vehicle.SpeedKmh!.Value, 1);
    }

    [Fact]
    public void Map_markers_glide_between_snapshots_by_identity()
    {
        var interpolator = new MapMarkerInterpolator();
        interpolator.Ingest(new[]
        {
            new MapMarkerInterpolator.Point("a", 0, 0),
            new MapMarkerInterpolator.Point("b", 100, 0)
        }, nowSeconds: 0);
        // Overtake: list order swaps, identities must not cross.
        interpolator.Ingest(new[]
        {
            new MapMarkerInterpolator.Point("b", 110, 0),
            new MapMarkerInterpolator.Point("a", 50, 0)
        }, nowSeconds: 0.1);
        var mid = interpolator.Sample(0.15);
        Assert.Equal(25, mid["a"].X, 1);
        Assert.Equal(105, mid["b"].X, 1);
        var end = interpolator.Sample(10); // never extrapolates past exact data
        Assert.Equal(50, end["a"].X, 1);
    }

    [Fact]
    public void Lap_analysis_prefers_complete_laps_and_interpolates_channels()
    {
        var samples = new List<LapTraceSample>();
        // Partial fragment (fast because it is short) + one complete lap.
        for (var i = 0; i < 40; i++)
            samples.Add(new LapTraceSample(i * 0.05, 200, 1, 0, 0, 5, false,
                i, i, 0.5 + i * 0.005, 2, 1));
        for (var i = 0; i <= 200; i++)
            samples.Add(new LapTraceSample(10 + i * 0.45, 200, i / 200.0, 0, 0, 4, false,
                i * 2, i, i / 200.0, 1, 2));
        var segments = LapTraceAnalysis.SegmentLaps(samples);
        var complete = Assert.Single(segments, s => s.IsComplete);
        Assert.Equal(2, complete.LapNumber);
        var throttle = LapTraceAnalysis.ValueAtProgress(complete, 0.505, s => s.Throttle);
        Assert.NotNull(throttle);
        Assert.InRange(throttle!.Value, 0.5, 0.51);
        Assert.NotNull(LapTraceAnalysis.PositionAtProgress(complete, 0.505));
    }
}
