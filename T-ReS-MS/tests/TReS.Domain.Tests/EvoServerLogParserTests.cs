using System;
using System.Text;
using TReS.Adapters.EVO;
using TReS.Domain;
using Xunit;

namespace TReS.Domain.Tests;

public sealed class EvoServerLogParserTests
{
    [Fact]
    public void Builds_provisional_practice_standings_from_dedicated_server_laps()
    {
        var now = new DateTimeOffset(2026, 12, 19, 20, 0, 10, TimeSpan.Zero);
        var log = BuildLog(now, "QualifyingRemote session created", includeRace: false);

        Assert.True(EvoServerLogParser.TryParse(log, now, TimeSpan.FromSeconds(45), out var parsed));
        var snapshot = parsed!;
        Assert.Equal(SessionPhase.Qualifying, snapshot.Phase);
        Assert.True(snapshot.IsProvisional);
        Assert.Equal(2, snapshot.Cars.Count);
        Assert.Equal("Driver One", snapshot.Cars[0].DriverName);
        Assert.Equal("ks_porsche_911_gt3_r", snapshot.Cars[0].CarModel);
        Assert.Equal(1, snapshot.Cars[0].OverallPosition);
        Assert.Equal(2, snapshot.Cars[1].OverallPosition);
        Assert.Equal(TimeSpan.FromMilliseconds(90000), snapshot.Cars[0].BestLap);
        Assert.Equal(2.5, snapshot.Cars[1].Gap!.Value);
    }

    [Fact]
    public void Does_not_fabricate_race_positions_from_lap_crossings()
    {
        var now = new DateTimeOffset(2026, 12, 19, 20, 0, 10, TimeSpan.Zero);
        var log = BuildLog(now, "RaceRemote session created", includeRace: true);

        Assert.True(EvoServerLogParser.TryParse(log, now, TimeSpan.FromSeconds(45), out var parsed));
        Assert.Equal(SessionPhase.Race, parsed!.Phase);
        Assert.All(parsed.Cars, car =>
        {
            Assert.Null(car.OverallPosition);
            Assert.Null(car.Gap);
        });
    }

    [Fact]
    public void Rejects_stale_server_log()
    {
        var now = new DateTimeOffset(2026, 12, 19, 20, 5, 0, TimeSpan.Zero);
        var log = BuildLog(now.AddMinutes(-5), "QualifyingRemote session created", includeRace: false);
        Assert.False(EvoServerLogParser.TryParse(log, now, TimeSpan.FromSeconds(45), out _));
    }

    [Fact]
    public void Enriches_shared_memory_positions_with_server_log_identity_and_timing()
    {
        var now = new DateTimeOffset(2026, 12, 19, 20, 0, 10, TimeSpan.Zero);
        var graphics = new byte[8192];
        var staticPage = new byte[2048];
        WriteUInt64(graphics, 24, 1);
        WriteUInt64(graphics, 32, 2);
        WriteInt32(graphics, 2388, 1);
        WriteString(graphics, 3020, 33, "Player");
        WriteVector(graphics, 3124, 10, 20, 30);
        graphics[3852] = 1;
        WriteUInt64(graphics, 3940, 1);
        WriteUInt64(graphics, 3948, 2);
        Assert.True(EvoSnapshotMapper.TryCreateSnapshot(graphics, staticPage, now, out var baseSnapshot));

        var log = BuildLog(now, "QualifyingRemote session created", includeRace: false);
        Assert.True(EvoServerLogParser.TryParse(log, now, TimeSpan.FromSeconds(45), out var logSnapshot));
        var merged = EvoSnapshotEnricher.Merge(baseSnapshot!, logSnapshot!);

        var player = Assert.Single(merged.Cars);
        Assert.True(player.IsPlayer);
        Assert.Equal("Driver One", player.Driver.DisplayName);
        Assert.Equal("ks_porsche_911_gt3_r", player.Driver.CarModel);
        Assert.Equal(1, player.OverallPosition);
        Assert.Equal(TimeSpan.FromMilliseconds(90000), player.BestLap);
        Assert.Equal(PositionKind.World3D, player.Position!.Kind);
        Assert.True(merged.IsProvisional);
    }

    private static string BuildLog(DateTimeOffset timestamp, string sessionMarker, bool includeRace)
    {
        var t0 = timestamp.AddSeconds(-10);
        var id1 = "00000000000000020000000000000001";
        var id2 = "00000000000000040000000000000003";
        var sb = new StringBuilder();
        Add(sb, t0, sessionMarker);
        Add(sb, t0.AddSeconds(1), $"76561198000000001 connected (true) on car ks_porsche_911_gt3_r, with new carId {id1}");
        Add(sb, t0.AddSeconds(2), $"Car [{id1}] assigned for driver Driver One [");
        Add(sb, t0.AddSeconds(3), $"76561198000000002 connected (true) on car ks_ferrari_296_gt3, with new carId {id2}");
        Add(sb, t0.AddSeconds(4), $"Car [{id2}] assigned for driver Driver Two [");
        Add(sb, t0.AddSeconds(5), "Server updated: 2 players");
        Add(sb, t0.AddSeconds(6), $"New lap carId {id1}: 01:32.500");
        Add(sb, t0.AddSeconds(7), $"New lap carId {id2}: 01:30.000");
        Add(sb, t0.AddSeconds(8), $"New lap carId {id1}: 01:35.000");
        return sb.ToString();
    }

    private static void Add(StringBuilder sb, DateTimeOffset timestamp, string message) =>
        sb.Append('[').Append(timestamp.ToString("yyyy-MM-dd'T'HH:mm:ss.fff'Z'"))
            .Append("] [INFO] [Server] ").AppendLine(message);

    private static void WriteString(byte[] buffer, int offset, int length, string value)
    {
        var bytes = Encoding.ASCII.GetBytes(value);
        Array.Copy(bytes, 0, buffer, offset, Math.Min(bytes.Length, length - 1));
    }

    private static void WriteVector(byte[] buffer, int offset, float x, float y, float z)
    {
        WriteSingle(buffer, offset, x);
        WriteSingle(buffer, offset + 4, y);
        WriteSingle(buffer, offset + 8, z);
    }

    private static void WriteInt32(byte[] buffer, int offset, int value) =>
        System.Buffers.Binary.BinaryPrimitives.WriteInt32LittleEndian(buffer.AsSpan(offset, 4), value);

    private static void WriteUInt64(byte[] buffer, int offset, ulong value) =>
        System.Buffers.Binary.BinaryPrimitives.WriteUInt64LittleEndian(buffer.AsSpan(offset, 8), value);

    private static void WriteSingle(byte[] buffer, int offset, float value) =>
        WriteInt32(buffer, offset, BitConverter.SingleToInt32Bits(value));
}
