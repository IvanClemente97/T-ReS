using System.Text;
using TReS.Adapters.LMU;
using TReS.Domain;
using Xunit;

namespace TReS.Domain.Tests;

public sealed class LmuJsonPacketParserTests
{
    [Fact]
    public void Parses_session_info()
    {
        const string json = """
        {"Type":"ScoringInfoV01","mTrackName":"Spa","mNumVehicles":2,"mLapDist":7004.5,
         "mCurrentET":120.5,"mEndET":3600.0,"mSession":10,"mGamePhase":5}
        """;

        Assert.True(LmuJsonPacketParser.TryParseSessionInfo(Encoding.UTF8.GetBytes(json), out var session));
        Assert.Equal("Spa", session!.TrackName);
        Assert.Equal(2, session.VehicleCount);
        Assert.Equal(7004.5, session.TrackLengthMeters);
    }

    [Fact]
    public void Rejects_wrong_packet_type_and_malformed_json()
    {
        Assert.False(LmuJsonPacketParser.TryParseSessionInfo(
            Encoding.UTF8.GetBytes("{\"Type\":\"TelemInfoV01\"}"), out _));
        Assert.False(LmuJsonPacketParser.TryParseScoringChunk(Encoding.UTF8.GetBytes("{bad"), out _));
    }

    [Fact]
    public void Parses_scoring_chunk_with_vehicle_identity_timing_and_world_position()
    {
        const string json = """
        {"Type":"ScoringVehicles","mScoringSeq":44,"mChunk":0,"mVehicles":[
          {"mID":7,"mDriverName":"Driver A","mVehicleName":"Porsche 963","mVehicleClass":"Hypercar",
           "mPlace":1,"mTotalLaps":12,"mBestLapTime":115.2,"mLastLapTime":116.1,
           "mTimeBehindLeader":0.0,"mLapsBehindLeader":0,"mLapDist":2200.0,
           "mPos":{"x":1.0,"y":2.0,"z":3.0}}
        ]}
        """;

        Assert.True(LmuJsonPacketParser.TryParseScoringChunk(Encoding.UTF8.GetBytes(json), out var chunk));
        var vehicle = Assert.Single(chunk!.Vehicles);
        Assert.Equal(7, vehicle.Id);
        Assert.Equal("Hypercar", vehicle.VehicleClass);
        Assert.Equal(1.0, vehicle.WorldX);
        Assert.Equal(116.1, vehicle.LastLapSeconds);
    }

    [Fact]
    public void Assembler_waits_for_all_unique_vehicle_ids_across_chunks()
    {
        var assembler = new LmuScoringChunkAssembler();
        assembler.BeginSequence(44, 3);
        var first = new LmuScoringChunk(44, 0, new[]
        {
            Vehicle(1, 1),
            Vehicle(2, 2)
        });
        var second = new LmuScoringChunk(44, 1, new[]
        {
            Vehicle(2, 2),
            Vehicle(3, 3)
        });

        Assert.False(assembler.Accept(first).IsComplete);
        var completed = assembler.Accept(second);

        Assert.True(completed.IsComplete);
        Assert.Equal(3, completed.Vehicles.Count);
    }

    [Fact]
    public void New_scoring_sequence_discards_previous_grid()
    {
        var assembler = new LmuScoringChunkAssembler();
        assembler.BeginSequence(44, 2);
        assembler.Accept(new LmuScoringChunk(44, 0, new[] { Vehicle(1, 1) }));

        var next = assembler.Accept(new LmuScoringChunk(45, 0, new[] { Vehicle(2, 1) }));

        Assert.Equal(45, next.ScoringSequence);
        Assert.Single(next.Vehicles);
        Assert.False(next.IsComplete);
    }

    [Fact]
    public void Mapper_preserves_unknown_manufacturer_and_requires_complete_grid()
    {
        var session = new LmuSessionInfo("Spa", 1, 7004, 100, 3600, 10, 5);
        var assembly = new LmuScoringAssembly(44, 1, new[] { Vehicle(7, 1) with
        {
            DriverName = "Driver A",
            VehicleName = "Porsche 963",
            VehicleClass = "Hypercar",
            WorldX = 1,
            WorldY = 2,
            WorldZ = 3,
            TimeBehindLeaderSeconds = 0
        }});

        Assert.True(LmuSnapshotMapper.TryCreateSnapshot(session, assembly, DateTimeOffset.UtcNow, out var snapshot));
        var car = Assert.Single(snapshot!.Cars);
        Assert.Equal("Porsche 963", car.Driver.CarModel);
        Assert.Null(car.Driver.Manufacturer);
        Assert.Equal(GapKind.TimeToLeader, car.Gap!.Kind);
        Assert.Equal(PositionKind.World3D, car.Position!.Kind);

        Assert.False(LmuSnapshotMapper.TryCreateSnapshot(session,
            assembly with { Vehicles = Array.Empty<LmuScoringVehicle>() },
            DateTimeOffset.UtcNow, out _));
    }

    [Fact]
    public void Mapper_uses_track_progress_when_world_position_is_unavailable()
    {
        var session = new LmuSessionInfo("Spa", 1, 7000, 100, 3600, 10, 5);
        var vehicle = Vehicle(7, 1) with
        {
            DriverName = "Driver A",
            LapDistanceMeters = 3500,
            WorldX = null,
            WorldY = null,
            WorldZ = null
        };
        var assembly = new LmuScoringAssembly(44, 1, new[] { vehicle });

        Assert.True(LmuSnapshotMapper.TryCreateSnapshot(session, assembly, DateTimeOffset.UtcNow, out var snapshot));
        var car = Assert.Single(snapshot!.Cars);
        Assert.Equal("lmu-driver:DRIVER A", car.Driver.DriverId);
        Assert.Equal(PositionKind.TrackProgress, car.Position!.Kind);
        Assert.Equal(0.5, car.Position.Progress);
    }

    private static LmuScoringVehicle Vehicle(int id, int place) =>
        new(id, $"Driver {id}", $"Car {id}", "GT3", place, 1,
            120, 121, 2, 0, 1000, null, null, null);
}
