using System.IO;
using System.Text;
using TReS.Adapters.ACC;
using Xunit;

namespace TReS.Domain.Tests;

public sealed class AccBroadcastingPacketParserTests
{
    [Fact]
    public void Register_packet_contains_protocol_v2_and_utf8_strings()
    {
        var packet = AccBroadcastingPacketWriter.CreateRegister("T-ReS", "secret", 100, "");

        using var reader = new BinaryReader(new MemoryStream(packet));
        Assert.Equal(1, reader.ReadByte());
        Assert.Equal(2, reader.ReadByte());
        Assert.Equal("T-ReS", ReadString(reader));
        Assert.Equal("secret", ReadString(reader));
        Assert.Equal(100, reader.ReadInt32());
        Assert.Equal("", ReadString(reader));
    }

    [Fact]
    public void Parses_registration_result()
    {
        var packet = Build(writer =>
        {
            writer.Write((byte)1);
            writer.Write(1234);
            writer.Write((byte)1);
            writer.Write((byte)1);
            WriteString(writer, "");
        });

        Assert.True(AccBroadcastingPacketParser.TryParse(packet, out var parsed));
        var result = Assert.IsType<AccRegistrationResult>(parsed);
        Assert.Equal(1234, result.ConnectionId);
        Assert.True(result.ConnectionSuccess);
        Assert.False(result.IsReadonly);
    }

    [Fact]
    public void Parses_entry_list_car_and_driver_identity()
    {
        var packet = Build(writer =>
        {
            writer.Write((byte)6);
            writer.Write((ushort)7);
            writer.Write((byte)12);
            WriteString(writer, "Team One");
            writer.Write(42);
            WriteString(writer, "BMW M4 GT3");
            WriteString(writer, "Team One #42");
            writer.Write((byte)3);
            writer.Write((byte)1);
            writer.Write((ushort)9);
            writer.Write((byte)1);
            WriteString(writer, "First");
            WriteString(writer, "Last");
            WriteString(writer, "Nick");
            WriteString(writer, "NCK");
            writer.Write((byte)2);
        });

        Assert.True(AccBroadcastingPacketParser.TryParse(packet, out var parsed));
        var car = Assert.IsType<AccEntryListCar>(parsed);
        Assert.Equal(7, car.CarIndex);
        Assert.Equal("Team One", car.TeamName);
        Assert.Equal("BMW M4 GT3", car.TeamCarName);
        Assert.Equal("Nick", Assert.Single(car.Drivers).Nickname);
        Assert.Equal((byte)3, car.CupCategory);
    }

    [Fact]
    public void Parses_realtime_car_update_and_three_lap_records()
    {
        var packet = Build(writer =>
        {
            writer.Write((byte)3);
            writer.Write((ushort)7);
            writer.Write((ushort)9);
            writer.Write((byte)3); // reverse gear after -2 adjustment
            writer.Write(10.5f);
            writer.Write(20.5f);
            writer.Write(1.25f);
            writer.Write((byte)1);
            writer.Write((ushort)240);
            writer.Write((ushort)1);
            writer.Write((ushort)2);
            writer.Write((ushort)1);
            writer.Write(0.75f);
            writer.Write((ushort)15);
            writer.Write(250);
            WriteLap(writer, 120000, 7, 9);
            WriteLap(writer, 121000, 7, 9);
            WriteLap(writer, 60000, 7, 9);
        });

        Assert.True(AccBroadcastingPacketParser.TryParse(packet, out var parsed));
        var update = Assert.IsType<AccRealtimeCarUpdate>(parsed);
        Assert.Equal(7, update.CarIndex);
        Assert.Equal(9, update.DriverIndex);
        Assert.Equal(1, update.Gear);
        Assert.Equal(1, update.OverallPosition);
        Assert.Equal(2, update.ClassPosition);
        Assert.Equal(0.75f, update.SplinePosition);
        Assert.Equal(121000, update.LastLap.LapTimeMilliseconds);
    }

    [Fact]
    public void Rejects_truncated_or_unknown_packets()
    {
        Assert.False(AccBroadcastingPacketParser.TryParse(new byte[] { 1, 2 }, out _));
        Assert.False(AccBroadcastingPacketParser.TryParse(new byte[] { 99 }, out _));
    }

    private static byte[] Build(Action<BinaryWriter> write)
    {
        using var stream = new MemoryStream();
        using var writer = new BinaryWriter(stream, Encoding.UTF8, leaveOpen: true);
        write(writer);
        return stream.ToArray();
    }

    private static void WriteLap(BinaryWriter writer, int time, ushort carIndex, ushort driverIndex)
    {
        writer.Write(time);
        writer.Write(carIndex);
        writer.Write(driverIndex);
        writer.Write((byte)3);
        writer.Write(40000);
        writer.Write(41000);
        writer.Write(42000);
        writer.Write((byte)0);
        writer.Write((byte)1);
        writer.Write((byte)0);
        writer.Write((byte)0);
    }

    private static void WriteString(BinaryWriter writer, string value)
    {
        var bytes = Encoding.UTF8.GetBytes(value);
        writer.Write((ushort)bytes.Length);
        writer.Write(bytes);
    }

    private static string ReadString(BinaryReader reader)
    {
        var length = reader.ReadUInt16();
        return Encoding.UTF8.GetString(reader.ReadBytes(length));
    }
}
