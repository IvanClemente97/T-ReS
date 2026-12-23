using System;
using System.IO;
using System.Text;
using TReS.Adapters.F1;
using Xunit;

namespace TReS.Domain.Tests;

/// <summary>
/// Event (3), Final Classification (8) and Tyre Sets (12) parsers, built
/// from the official EA layouts: Event 45 B in every format, Final
/// Classification 1020/1042/1042/1134 B (2023/2024/2025/2026), Tyre Sets
/// 231 B. Truncated datagrams must be rejected, never half-applied.
/// </summary>
public sealed class HistoryPacketTests
{
    private static byte[] Build(ushort format, byte packetId, Action<BinaryWriter> body)
    {
        using var stream = new MemoryStream();
        using var writer = new BinaryWriter(stream, Encoding.UTF8, leaveOpen: true);
        writer.Write(format);
        writer.Write((byte)25);
        writer.Write((byte)1);
        writer.Write((byte)0);
        writer.Write((byte)1);
        writer.Write(packetId);
        writer.Write(123456789UL);
        writer.Write(3600f);
        writer.Write(1000u);
        writer.Write(1000u);
        writer.Write((byte)6);
        writer.Write((byte)255);
        body(writer);
        writer.Flush();
        return stream.ToArray();
    }

    private static byte[] EventPacket(ushort format, string code, Action<BinaryWriter> detail) =>
        Build(format, 3, writer =>
        {
            writer.Write(Encoding.ASCII.GetBytes(code));
            var start = writer.BaseStream.Position;
            detail(writer);
            var written = writer.BaseStream.Position - start;
            writer.Write(new byte[12 - written]);
        });

    [Theory]
    [InlineData(2023)]
    [InlineData(2024)]
    [InlineData(2025)]
    [InlineData(2026)]
    public void Parses_penalty_and_safety_car_events(ushort format)
    {
        var penalty = EventPacket(format, "PENA", writer =>
        {
            writer.Write((byte)4); // penalty type
            writer.Write((byte)17); // infringement
            writer.Write((byte)6); // vehicle
            writer.Write((byte)255); // other
            writer.Write((byte)5); // seconds
            writer.Write((byte)31); // lap
            writer.Write((byte)0); // places gained
        });
        Assert.Equal(45, penalty.Length);
        Assert.True(F1UdpPacketParser.TryParse(penalty, out var parsed));
        var packet = Assert.IsType<F1EventPacket>(parsed);
        Assert.Equal((byte)6, packet.VehicleIndex);
        Assert.Equal((byte)5, packet.PenaltyTimeSeconds);
        Assert.Equal((byte)31, packet.LapNumber);
        var record = F1SnapshotMapper.ToSessionEvent(packet, _ => "HADJAR");
        Assert.Equal("Penalización", record.Label);
        Assert.Contains("+5 s", record.Detail);

        var safetyCar = EventPacket(format, "SCAR", writer =>
        {
            writer.Write((byte)2);
            writer.Write((byte)0);
        });
        Assert.True(F1UdpPacketParser.TryParse(safetyCar, out var parsedSc));
        var sc = Assert.IsType<F1EventPacket>(parsedSc);
        Assert.Equal("Safety car virtual", F1SnapshotMapper.ToSessionEvent(sc).Label);
    }

    [Fact]
    public void Unknown_event_code_is_kept_verbatim_and_truncated_is_rejected()
    {
        var unknown = EventPacket(2026, "ZZZZ", _ => { });
        Assert.True(F1UdpPacketParser.TryParse(unknown, out var parsed));
        Assert.Equal("ZZZZ", Assert.IsType<F1EventPacket>(parsed).EventCode);

        var truncated = unknown[..40];
        Assert.False(F1UdpPacketParser.TryParse(truncated, out var rejected, out var reason));
        Assert.Null(rejected);
        Assert.NotNull(reason);
    }

    private static byte[] FinalClassificationPacket(ushort format)
    {
        var cars = format == 2026 ? 24 : 22;
        return Build(format, 8, writer =>
        {
            writer.Write((byte)20);
            for (var i = 0; i < cars; i++)
            {
                writer.Write((byte)(i + 1)); // position
                writer.Write((byte)57); // num laps
                writer.Write((byte)(i + 1)); // grid
                writer.Write((byte)(i == 0 ? 25 : 0)); // points
                writer.Write((byte)1); // pit stops
                writer.Write((byte)3); // finished
                if (format != 2023)
                    writer.Write((byte)2); // result reason
                writer.Write(81402u); // best lap ms
                writer.Write(5400.0 + i * 2.5); // total race time
                writer.Write((byte)0); // penalties time
                writer.Write((byte)0); // num penalties
                writer.Write((byte)2); // tyre stints
                writer.Write(new byte[] { 18, 19, 0, 0, 0, 0, 0, 0 });
                writer.Write(new byte[] { 16, 17, 0, 0, 0, 0, 0, 0 });
                writer.Write(new byte[] { 23, 57, 0, 0, 0, 0, 0, 0 });
            }
        });
    }

    [Theory]
    [InlineData(2023, 1020)]
    [InlineData(2024, 1042)]
    [InlineData(2025, 1042)]
    [InlineData(2026, 1134)]
    public void Parses_final_classification_all_formats(ushort format, int expectedSize)
    {
        var payload = FinalClassificationPacket(format);
        Assert.Equal(expectedSize, payload.Length);
        Assert.Equal(expectedSize, F1UdpPacketParser.ExpectedSize(format, 8));
        Assert.True(F1UdpPacketParser.TryParse(payload, out var parsed));
        var packet = Assert.IsType<F1FinalClassificationPacket>(parsed);
        var entries = F1SnapshotMapper.ToFinalClassification(packet);
        Assert.Equal(20, entries.Count);
        Assert.Equal(25, entries[0].Points);
        Assert.Equal(TimeSpan.FromMilliseconds(81402), entries[0].BestLap);
        Assert.Equal(new[] { "Blando", "Medio" }, entries[0].TyreStintCompounds);
        Assert.Equal(new[] { 23, 57 }, entries[0].TyreStintEndLaps);

        var truncated = payload[..^10];
        Assert.False(F1UdpPacketParser.TryParse(truncated, out _));
    }

    [Theory]
    [InlineData(2023)]
    [InlineData(2026)]
    public void Parses_tyre_sets(ushort format)
    {
        var payload = Build(format, 12, writer =>
        {
            writer.Write((byte)6); // car index
            for (var i = 0; i < 20; i++)
            {
                writer.Write((byte)(i < 13 ? 18 : 7)); // actual
                writer.Write((byte)(i < 13 ? 16 : 7)); // visual
                writer.Write((byte)(i * 3)); // wear
                writer.Write((byte)1); // available
                writer.Write((byte)0); // recommended session
                writer.Write((byte)20); // life span
                writer.Write((byte)25); // usable life
                writer.Write((short)-120); // lap delta ms
                writer.Write((byte)(i == 2 ? 1 : 0)); // fitted
            }

            writer.Write((byte)2); // fitted index
        });
        Assert.Equal(231, payload.Length);
        Assert.True(F1UdpPacketParser.TryParse(payload, out var parsed));
        var packet = Assert.IsType<F1TyreSetsPacket>(parsed);
        var sets = F1SnapshotMapper.ToTyreSets(packet);
        Assert.Equal(20, sets.Count);
        Assert.True(sets[2].Fitted);
        Assert.Equal("C3", sets[0].ActualCompound);
        Assert.Equal("Blando", sets[0].VisualCompound);

        Assert.False(F1UdpPacketParser.TryParse(payload[..200], out _));
    }
}
