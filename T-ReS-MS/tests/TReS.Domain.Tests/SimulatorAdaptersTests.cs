using System;
using System.Buffers.Binary;
using System.Text;
using TReS.Adapters.Simulators;
using TReS.Domain;
using Xunit;

namespace TReS.Domain.Tests;

/// <summary>
/// Synthetic buffers built from the documented layouts (not from the parsers):
/// ISI scoring/telemetry, AMS2 $pcars2$, Kunos acpmf_* and CSP JSON schema v1.
/// They prove decoding, not a real session; physical validation is Ivan's.
/// </summary>
public sealed class SimulatorAdaptersTests
{
    [Fact]
    public void Lmu_native_maps_grid_player_fuel_and_virtual_energy()
    {
        var data = new byte[IsiSnapshotMapper.LmuObjectSize];
        WriteIsiScoring(data, 1640, 2216);
        var telem = 129320;
        data[telem] = 2; data[telem + 1] = 0; data[telem + 2] = 1;
        WriteIsiTelemetry(data, telem + 8, id: 7);
        WriteIsiTelemetry(data, telem + 8 + 1920, id: 8);

        Assert.True(IsiSnapshotMapper.TryCreateLmuNative(data, DateTimeOffset.UtcNow, out var snapshot));
        Assert.Equal("lmu", snapshot!.SimulatorId);
        Assert.Equal(SessionPhase.Race, snapshot.Phase);
        Assert.Equal(2, snapshot.Cars.Count);
        var player = Assert.Single(snapshot.Cars, c => c.IsPlayer);
        Assert.Equal(1, player.OverallPosition);
        Assert.Equal(55.0, player.FuelLiters);
        Assert.Equal(80, player.VirtualEnergyPercent!.Value, 1);
        Assert.Equal(TimeSpan.FromSeconds(30), player.BestSector1Time);
        Assert.Equal(TimeSpan.FromSeconds(35), player.BestSector2Time);
        // Best S3 is not derivable from ISI cumulative bests; last-lap S3 is.
        Assert.Null(player.BestSector3Time);
        Assert.Equal(TimeSpan.FromSeconds(31), player.Sector1Time);
        Assert.Equal(TimeSpan.FromSeconds(36), player.Sector2Time);
        Assert.Equal(TimeSpan.FromSeconds(25), player.Sector3Time);
        Assert.Equal("HYPERCAR", player.Driver.VehicleClass);
        Assert.Equal(5, player.Gear);
        Assert.Equal(0.9, player.Throttle!.Value, 3);
        Assert.Equal(0.1, player.Brake!.Value, 3);
        var rival = Assert.Single(snapshot.Cars, c => !c.IsPlayer);
        Assert.Equal(2.5, rival.IntervalGap!.Value);
        Assert.Equal(PositionKind.World3D, rival.Position!.Kind);
    }

    [Fact]
    public void Rf2_requires_coherent_versions_and_maps_scoring()
    {
        var scoring = new byte[IsiSnapshotMapper.Rf2ScoringSize];
        var telemetry = new byte[IsiSnapshotMapper.Rf2TelemetrySize];
        WriteU32(scoring, 0, 4); WriteU32(scoring, 4, 4);
        WriteU32(telemetry, 0, 4); WriteU32(telemetry, 4, 4);
        WriteI32(telemetry, 12, 2);
        WriteIsiScoring(scoring, 16, 576);
        WriteIsiTelemetry(telemetry, 16, id: 7);
        WriteIsiTelemetry(telemetry, 16 + 1920, id: 8);

        Assert.True(IsiSnapshotMapper.TryCreateRf2(scoring, telemetry, DateTimeOffset.UtcNow, out var snapshot));
        Assert.Equal("rf2", snapshot!.SimulatorId);
        Assert.Equal(2, snapshot.Cars.Count);

        WriteU32(scoring, 4, 5); // torn read
        Assert.False(IsiSnapshotMapper.TryCreateRf2(scoring, telemetry, DateTimeOffset.UtcNow, out _));
    }

    [Fact]
    public void Ams2_maps_participants_and_player_physics()
    {
        var data = new byte[Ams2SnapshotMapper.SharedMemorySize];
        WriteU32(data, 0, 14); WriteU32(data, 8, 2); WriteU32(data, 12, 5);
        WriteI32(data, 20, 0); WriteI32(data, 24, 2);
        WriteParticipant(data, 0, "Ivan", 1, 10, 100, 200);
        WriteParticipant(data, 1, "Rival", 2, 10, 120, 210);
        WriteAscii(data, 6576, 64, "Interlagos");
        WriteAscii(data, 6640, 64, "GP");
        WriteF32(data, 6704, 4309);
        WriteU32(data, 6572, 20);
        WriteF32(data, 6840, 0.5f); WriteF32(data, 6844, 100);
        WriteF32(data, 6848, 50); WriteF32(data, 6860, 0.2f); WriteF32(data, 6864, 0.9f);
        WriteI32(data, 6876, 5);
        WriteF32(data, 8944, 90); WriteF32(data, 8948, 91);
        WriteF32(data, 9200, 92); WriteF32(data, 9204, 93);
        WriteAscii(data, 11056, 64, "GT3");
        WriteAscii(data, 11120, 64, "GT3");
        WriteAscii(data, 15152, 64, "GT3");
        WriteAscii(data, 15216, 64, "GT3");

        Assert.True(Ams2SnapshotMapper.TryCreateSnapshot(data, DateTimeOffset.UtcNow, out var snapshot));
        Assert.Equal("ams2", snapshot!.SimulatorId);
        Assert.Equal(SessionPhase.Race, snapshot.Phase);
        var player = Assert.Single(snapshot.Cars, c => c.IsPlayer);
        Assert.Equal(50.0, player.FuelLiters);
        Assert.Equal(180, player.SpeedKmh);
        Assert.Equal(5, player.Gear);
        Assert.Equal(TimeSpan.FromSeconds(90), player.BestLap);
    }

    [Fact]
    public void Ams2_rejects_unknown_layout_version()
    {
        var data = new byte[Ams2SnapshotMapper.SharedMemorySize];
        WriteU32(data, 0, 99); WriteU32(data, 8, 2); WriteI32(data, 24, 1);
        Assert.False(Ams2SnapshotMapper.TryCreateSnapshot(data, DateTimeOffset.UtcNow, out _));
    }

    [Fact]
    public void Ac_memory_normalizes_gear_and_reads_player()
    {
        var physics = new byte[AcSharedMemoryMapper.PhysicsSize];
        var graphics = new byte[AcSharedMemoryMapper.AccGraphicsSize];
        var staticPage = new byte[AcSharedMemoryMapper.StaticSize];
        WriteF32(physics, 4, 0.8f); WriteF32(physics, 8, 0.1f); WriteF32(physics, 12, 40);
        WriteI32(physics, 16, 4); // memory gear 4 = 3rd
        WriteF32(physics, 28, 200);
        WriteI32(graphics, 4, 2); WriteI32(graphics, 8, 2);
        WriteI32(graphics, 132, 3); WriteI32(graphics, 136, 2);
        WriteI32(graphics, 144, 121000); WriteI32(graphics, 148, 118000);
        WriteF32(graphics, 248, 0.5f);
        WriteI32(graphics, 252, 1);
        WriteF32(graphics, 256, 10); WriteF32(graphics, 260, 0); WriteF32(graphics, 264, 20);
        WriteI32(graphics, 976, 42); WriteI32(graphics, 1216, 42);
        WriteUtf16(staticPage, 68, 33, "ks_gt3");
        WriteUtf16(staticPage, 134, 33, "spa");
        WriteUtf16(staticPage, 200, 33, "Ivan");
        WriteF32(staticPage, 520, 7004);

        Assert.True(AcSharedMemoryMapper.TryParsePlayer(physics, graphics, staticPage,
            isAcc: true, "acc", DateTimeOffset.UtcNow, out var data));
        Assert.Equal(3, data!.PlayerCar.Gear);
        Assert.Equal(40.0, data.PlayerCar.FuelLiters);
        Assert.Equal(200, data.PlayerCar.SpeedKmh);
        Assert.Equal("spa", data.Track);
    }

    [Fact]
    public void Csp_json_maps_grid_and_rejects_unknown_schema()
    {
        var json = """
        {"schema":"tres-csp","version":1,"track":"ks_silverstone","layout":"gp",
         "trackLengthMeters":5891,"cars":[
          {"index":0,"isPlayer":true,"driverName":"Ivan","carName":"GT3","position":2,
           "lapCount":5,"bestLapMs":118000,"lastLapMs":119000,"x":1,"y":0,"z":2,
           "spline":0.5,"speedKmh":180,"gas":0.9,"brake":0,"gear":4,"inPitlane":false},
          {"index":1,"driverName":"Rival","carName":"GT3","position":1,"lapCount":5,
           "x":3,"y":0,"z":4,"spline":0.51,"speedKmh":182,"gear":4}]}
        """;
        Assert.True(CspSnapshotParser.TryParse(Encoding.UTF8.GetBytes(json),
            DateTimeOffset.UtcNow, out var snapshot));
        Assert.Equal(2, snapshot!.Cars.Count);
        Assert.True(snapshot.Cars[1].IsPlayer);

        Assert.False(CspSnapshotParser.TryParse(Encoding.UTF8.GetBytes("{\"schema\":\"otro\"}"),
            DateTimeOffset.UtcNow, out _));
    }

    private static void WriteIsiScoring(byte[] data, int info, int vehicles)
    {
        WriteAscii(data, info, 64, "Le Mans");
        WriteI32(data, info + 64, 10); // race
        WriteF64(data, info + 72, 600);
        WriteF64(data, info + 80, 3600);
        WriteI32(data, info + 88, 0);
        WriteF64(data, info + 96, 13626);
        WriteI32(data, info + 112, 2);
        data[info + 116] = 5;
        WriteF64(data, info + 240, 20);
        WriteF64(data, info + 248, 30);
        WriteVehicle(data, vehicles, id: 7, driver: "Ivan", place: 1, isPlayer: true, x: 100, z: 200);
        WriteVehicle(data, vehicles + 592, id: 8, driver: "Rival", place: 2, isPlayer: false, x: 120, z: 210);
    }

    private static void WriteVehicle(byte[] data, int v, int id, string driver, byte place, bool isPlayer, double x, double z)
    {
        WriteI32(data, v, id);
        WriteAscii(data, v + 4, 32, driver);
        WriteAscii(data, v + 36, 64, "Hypercar");
        WriteI16(data, v + 100, 10);
        data[v + 102] = 1;
        WriteF64(data, v + 104, 6000);
        WriteF64(data, v + 128, 30);
        WriteF64(data, v + 136, 65);
        WriteF64(data, v + 144, 90);
        WriteF64(data, v + 152, 31);
        WriteF64(data, v + 160, 67);
        WriteF64(data, v + 168, 92);
        data[v + 196] = isPlayer ? (byte)1 : (byte)0;
        data[v + 199] = place;
        WriteAscii(data, v + 200, 32, "HYPERCAR");
        WriteF64(data, v + 232, place == 1 ? 0 : 2.5);
        WriteF64(data, v + 248, place == 1 ? 0 : 2.5);
        WriteF64(data, v + 272, x);
        WriteF64(data, v + 280, 0);
        WriteF64(data, v + 288, z);
        WriteF64(data, v + 296, 50);
        data[v + 586] = 128;
    }

    private static void WriteIsiTelemetry(byte[] data, int t, int id)
    {
        WriteI32(data, t, id);
        // TelemInfoV01 pack(4) spec offsets: gear 352, throttle 388,
        // brake 396, steering 404, fuel 524.
        WriteI32(data, t + 352, 5);
        WriteF64(data, t + 388, 0.9);
        WriteF64(data, t + 396, 0.1);
        WriteF64(data, t + 404, -0.2);
        WriteF64(data, t + 524, 55);
        WriteAscii(data, t + 636, 18, "Medium");
        WriteF64(data, t + 680, 0.45);
        WriteF32(data, t + 792, 0.8f);
        for (var wheel = 0; wheel < 4; wheel++)
        {
            var w = t + 864 + wheel * 264;
            WriteF64(data, w + 24, 500);
            WriteF64(data, w + 120, 200);
            WriteF64(data, w + 128, 350);
            WriteF64(data, w + 136, 360);
            WriteF64(data, w + 144, 355);
            WriteF64(data, w + 152, 0.2);
            WriteF64(data, w + 208, 340);
        }
    }

    private static void WriteParticipant(byte[] data, int index, string name, uint position, uint laps, float x, float z)
    {
        var p = 28 + index * 100;
        data[p] = 1;
        WriteAscii(data, p + 4, 64, name);
        WriteF32(data, p + 68, x);
        WriteF32(data, p + 72, 0);
        WriteF32(data, p + 76, z);
        WriteF32(data, p + 80, 2000);
        WriteU32(data, p + 84, position);
        WriteU32(data, p + 88, laps);
        WriteI32(data, p + 96, 1);
    }

    private static void WriteAscii(byte[] b, int o, int length, string value)
    {
        var bytes = Encoding.UTF8.GetBytes(value);
        Array.Copy(bytes, 0, b, o, Math.Min(bytes.Length, length - 1));
    }

    private static void WriteUtf16(byte[] b, int o, int wcharCount, string value)
    {
        var bytes = Encoding.Unicode.GetBytes(value);
        Array.Copy(bytes, 0, b, o, Math.Min(bytes.Length, wcharCount * 2 - 2));
    }

    private static void WriteI16(byte[] b, int o, short v) =>
        BinaryPrimitives.WriteInt16LittleEndian(b.AsSpan(o, 2), v);
    private static void WriteI32(byte[] b, int o, int v) =>
        BinaryPrimitives.WriteInt32LittleEndian(b.AsSpan(o, 4), v);
    private static void WriteU32(byte[] b, int o, uint v) =>
        BinaryPrimitives.WriteUInt32LittleEndian(b.AsSpan(o, 4), v);
    private static void WriteF32(byte[] b, int o, float v) => WriteI32(b, o, BitConverter.SingleToInt32Bits(v));
    private static void WriteF64(byte[] b, int o, double v) =>
        BinaryPrimitives.WriteInt64LittleEndian(b.AsSpan(o, 8), BitConverter.DoubleToInt64Bits(v));
}
