using System;
using System.Buffers.Binary;
using System.Text;
using TReS.Adapters.EVO;
using TReS.Domain;
using Xunit;

namespace TReS.Domain.Tests;

public sealed class EvoSnapshotMapperTests
{
    [Fact]
    public void Maps_all_active_coordinates_and_identifies_the_player_by_car_guid()
    {
        var graphics = new byte[8192];
        var staticPage = new byte[2048];
        WriteUInt64(graphics, 24, 1);
        WriteUInt64(graphics, 32, 2);
        WriteInt32(graphics, 2384, 8);
        WriteUInt32(graphics, 2388, 1);
        WriteUInt32(graphics, 2392, 2);
        WriteInt32(graphics, 2396, 121000);
        WriteInt32(graphics, 2400, 118000);
        WriteString(graphics, 3020, 33, "Player");
        WriteString(graphics, 3053, 33, "One");
        WriteString(graphics, 3086, 33, "ks_porsche_911_gt3_r");
        WriteVector(graphics, 3124, 1, 2, 3);
        WriteVector(graphics, 3136, 4, 5, 6);
        WriteSingle(graphics, 3844, 1.25f);
        WriteSingle(graphics, 3848, 2.5f);
        graphics[3852] = 2;
        WriteUInt64(graphics, 3940, 1);
        WriteUInt64(graphics, 3948, 2);
        WriteUInt64(graphics, 3956, 3);
        WriteUInt64(graphics, 3964, 4);

        WriteString(staticPage, 0, 15, "1.0");
        WriteString(staticPage, 15, 15, "2026.1");
        WriteInt32(staticPage, 32, 10);
        WriteString(staticPage, 36, 33, "Race");
        staticPage[69] = 1;
        staticPage[70] = 2;
        WriteString(staticPage, 136, 33, "silverstone");
        WriteString(staticPage, 169, 33, "gp");
        WriteSingle(staticPage, 204, 5891.0f);

        Assert.True(EvoSnapshotMapper.TryCreateSnapshot(graphics, staticPage,
            DateTimeOffset.UtcNow, out var snapshot));

        Assert.Equal(2, snapshot!.Cars.Count);
        var player = snapshot.Cars[0];
        Assert.True(player.IsPlayer);
        Assert.Equal("Player One", player.Driver.DisplayName);
        Assert.Equal("ks_porsche_911_gt3_r", player.Driver.CarModel);
        Assert.Equal(1, player.OverallPosition);
        Assert.Equal(8, player.CompletedLaps);
        Assert.Equal(TimeSpan.FromMilliseconds(118000), player.BestLap);
        Assert.Equal(GapKind.TimeToCarAhead, player.Gap!.Kind);
        Assert.Equal(1.25, player.Gap.Value);
        Assert.Equal(PositionKind.World3D, player.Position!.Kind);
        Assert.Null(player.Driver.Manufacturer);

        var rival = snapshot.Cars[1];
        Assert.False(rival.IsPlayer);
        Assert.Equal("EVO entry 2", rival.Driver.DisplayName);
        Assert.Equal("00000000000000040000000000000003", rival.ParticipantId!.Replace("evo:", ""));
        Assert.Equal(PositionKind.World3D, rival.Position!.Kind);
        Assert.Null(rival.OverallPosition);
        Assert.Null(rival.BestLap);
        Assert.Null(rival.Driver.CarModel);
        Assert.Equal("silverstone:gp", snapshot.TrackId);
    }

    [Fact]
    public void Uses_slot_identity_when_car_guid_extension_is_unavailable()
    {
        var graphics = new byte[8192];
        var staticPage = new byte[2048];
        graphics[3852] = 1;
        WriteVector(graphics, 3124, 1, 2, 3);

        Assert.True(EvoSnapshotMapper.TryCreateSnapshot(graphics, staticPage,
            DateTimeOffset.UtcNow, out var snapshot));
        var car = Assert.Single(snapshot!.Cars);
        Assert.Equal("evo-slot:0", car.ParticipantId);
        Assert.Equal("EVO slot 1", car.Driver.DisplayName);
        Assert.False(car.IsPlayer);
    }

    [Fact]
    public void Rejects_more_than_sixty_active_cars_and_short_pages()
    {
        var graphics = new byte[8192];
        var staticPage = new byte[2048];
        graphics[3852] = 61;
        Assert.False(EvoSnapshotMapper.TryCreateSnapshot(graphics, staticPage, DateTimeOffset.UtcNow, out _));
        Assert.False(EvoSnapshotMapper.TryCreateSnapshot(new byte[100], staticPage, DateTimeOffset.UtcNow, out _));
    }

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
        BinaryPrimitives.WriteInt32LittleEndian(buffer.AsSpan(offset, 4), value);

    private static void WriteUInt32(byte[] buffer, int offset, uint value) =>
        BinaryPrimitives.WriteUInt32LittleEndian(buffer.AsSpan(offset, 4), value);

    private static void WriteUInt64(byte[] buffer, int offset, ulong value) =>
        BinaryPrimitives.WriteUInt64LittleEndian(buffer.AsSpan(offset, 8), value);

    private static void WriteSingle(byte[] buffer, int offset, float value) =>
        WriteInt32(buffer, offset, BitConverter.SingleToInt32Bits(value));
}
