using System;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using TReS.Adapters.F1;
using TReS.Domain;
using Xunit;

namespace TReS.Domain.Tests;

public sealed class F1UdpPacketParserTests
{
    [Theory]
    [InlineData(2025, 25)]
    [InlineData(2026, 26)]
    public void Parses_session_header_and_session_packet(ushort format, byte year)
    {
        var packet = BuildSessionPacket(format, year);

        Assert.True(F1UdpPacketParser.TryParse(packet, out var parsed));
        var session = Assert.IsType<F1SessionPacket>(parsed);
        Assert.Equal(format, session.Header.PacketFormat);
        Assert.Equal((ulong)123456, session.Header.SessionUid);
        Assert.Equal((ushort)7000, session.TrackLengthMeters);
        Assert.Equal((byte)15, session.SessionType); // 15 = race (2024+ appendix)
        Assert.Equal((ushort)1800, session.SessionTimeLeftSeconds);
        Assert.Equal((ushort)3600, session.SessionDurationSeconds);
    }

    [Fact]
    public void Parses_2025_participants_with_byte_identifiers_and_livery_colour()
    {
        var packet = BuildParticipantsPacket(2025, 25);

        Assert.True(F1UdpPacketParser.TryParse(packet, out var parsed));
        var participants = Assert.IsType<F1ParticipantsPacket>(parsed);
        Assert.Equal(22, participants.Participants.Count);
        var driver = participants.Participants[0];
        Assert.Equal((ushort)1, driver.DriverId);
        Assert.Equal((ushort)2, driver.NetworkId);
        Assert.Equal((ushort)3, driver.TeamId);
        Assert.Equal("Driver One", driver.Name);
        Assert.Equal("#FF0000", driver.LiveryColours[0].ToHex());
    }

    [Fact]
    public void Parses_2026_participants_with_uint16_identifiers_and_24_slots()
    {
        var packet = BuildParticipantsPacket(2026, 26);

        Assert.True(F1UdpPacketParser.TryParse(packet, out var parsed));
        var participants = Assert.IsType<F1ParticipantsPacket>(parsed);
        Assert.Equal(24, participants.Participants.Count);
        Assert.Equal((ushort)300, participants.Participants[0].DriverId);
        Assert.Equal((ushort)400, participants.Participants[0].NetworkId);
        Assert.Equal((ushort)500, participants.Participants[0].TeamId);
    }

    [Theory]
    [InlineData(2025, 25, 22)]
    [InlineData(2026, 26, 24)]
    public void Parses_lap_data_for_all_format_slots(ushort format, byte year, int maxCars)
    {
        var packet = BuildLapPacket(format, year);

        Assert.True(F1UdpPacketParser.TryParse(packet, out var parsed));
        var lapData = Assert.IsType<F1LapDataPacket>(parsed);
        Assert.Equal(maxCars, lapData.Cars.Count);
        Assert.Equal(1, lapData.Cars[0].CarPosition);
        Assert.Equal(60000u, lapData.Cars[0].CurrentLapTimeMilliseconds);
        Assert.Equal(3500, lapData.Cars[0].LapDistanceMeters);
        Assert.Equal(2500, lapData.Cars[0].DeltaToLeaderMilliseconds);
    }

    [Fact]
    public void Maps_all_car_lap_progress_and_gap_without_fabricating_xyz()
    {
        var session = Assert.IsType<F1SessionPacket>(Parse(BuildSessionPacket(2025, 25)));
        var participants = Assert.IsType<F1ParticipantsPacket>(Parse(BuildParticipantsPacket(2025, 25)));
        var lapData = Assert.IsType<F1LapDataPacket>(Parse(BuildLapPacket(2025, 25)));

        Assert.True(F1SnapshotMapper.TryCreateSnapshot(session, participants, lapData,
            DateTimeOffset.UtcNow, out var snapshot));

        var car = Assert.Single(snapshot!.Cars);
        Assert.Equal("Driver One", car.Driver.DisplayName);
        Assert.Equal(44, car.RaceNumber);
        Assert.Equal("#FF0000", car.TeamColor);
        Assert.Equal(PositionKind.TrackProgress, car.Position!.Kind);
        Assert.Equal(0.5, car.Position.Progress);
        Assert.Equal(GapKind.TimeToLeader, car.Gap!.Kind);
        Assert.Equal(2.5, car.Gap.Value);
        Assert.Equal(3, car.CompletedLaps);
        Assert.Null(car.Driver.Manufacturer);
        Assert.Null(car.WorldX);
    }

    [Fact]
    public void Parses_fastest_lap_event_and_maps_it_to_the_matching_driver()
    {
        var eventPacket = Build(writer =>
        {
            WriteHeader(writer, 2025, 25, 3);
            writer.Write(Encoding.ASCII.GetBytes("FTLP"));
            writer.Write((byte)0);
            writer.Write(89.5f);
            writer.Write(new byte[7]); // rest of the 12 B event detail union
        });

        Assert.True(F1UdpPacketParser.TryParse(eventPacket, out var parsedEvent));
        var fastest = Assert.IsType<F1EventPacket>(parsedEvent);
        Assert.Equal((byte)0, fastest.VehicleIndex);
        Assert.Equal(89.5f, fastest.LapTimeSeconds);

        var session = Assert.IsType<F1SessionPacket>(Parse(BuildSessionPacket(2025, 25)));
        var participants = Assert.IsType<F1ParticipantsPacket>(Parse(BuildParticipantsPacket(2025, 25)));
        var lapData = Assert.IsType<F1LapDataPacket>(Parse(BuildLapPacket(2025, 25)));
        Assert.True(F1SnapshotMapper.TryCreateSnapshot(session, participants, lapData, fastest,
            DateTimeOffset.UtcNow, out var snapshot));
        Assert.Equal(TimeSpan.FromSeconds(89.5), Assert.Single(snapshot!.Cars).BestLap);
    }

    [Fact]
    public async Task Reuses_session_metadata_when_only_lap_data_is_recent()
    {
        var portReservation = new UdpClient(0);
        var port = ((IPEndPoint)portReservation.Client.LocalEndPoint!).Port;
        portReservation.Dispose();
        await using var adapter = new F1UdpTelemetryAdapter(port, TimeSpan.FromSeconds(2));
        using var sender = new UdpClient();
        var endpoint = new IPEndPoint(IPAddress.Loopback, port);

        await adapter.StartAsync(CancellationToken.None);
        var session = BuildSessionPacket(2025, 25);
        await sender.SendAsync(session, session.Length, endpoint);
        var participants = BuildParticipantsPacket(2025, 25);
        await sender.SendAsync(participants, participants.Length, endpoint);
        var initialLapData = BuildLapPacket(2025, 25);
        await sender.SendAsync(initialLapData, initialLapData.Length, endpoint);

        var initialDeadline = DateTimeOffset.UtcNow.AddSeconds(2);
        while (adapter.PacketsReceived < 3 && DateTimeOffset.UtcNow < initialDeadline)
            await Task.Delay(10);
        Assert.Equal(3L, adapter.PacketsReceived);

        // Let Session/Participants exceed the 2-second window, then send fresh dynamic data only.
        await Task.Delay(TimeSpan.FromMilliseconds(2100));
        var refreshedLapData = BuildLapPacket(2025, 25);
        await sender.SendAsync(refreshedLapData, refreshedLapData.Length, endpoint);

        SessionSnapshot? snapshot = null;
        var publishDeadline = DateTimeOffset.UtcNow.AddSeconds(2);
        while (snapshot is null && DateTimeOffset.UtcNow < publishDeadline)
        {
            snapshot = await adapter.ReadLatestAsync(CancellationToken.None);
            if (snapshot is null)
                await Task.Delay(10);
        }

        Assert.NotNull(snapshot);
        Assert.Equal("f1", snapshot!.SimulatorId);
        Assert.Single(snapshot.Cars);
    }

    [Theory]
    [InlineData((ushort)2023)]
    [InlineData((ushort)2024)]
    [InlineData((ushort)2025)]
    [InlineData((ushort)2026)]
    public void Parses_car_telemetry_and_status_in_every_format(ushort format)
    {
        var telemetry = Assert.IsType<F1CarTelemetryPacket>(
            Parse(BuildCarTelemetryPacket(format)));
        Assert.Equal(format == 2026 ? 24 : 22, telemetry.Cars.Count);
        var player = telemetry.Cars[0];
        Assert.Equal((ushort)287, player.SpeedKmh);
        Assert.Equal(0.5f, player.Throttle);
        Assert.Equal(0.25f, player.Brake);
        Assert.Equal((sbyte)-1, player.Gear);
        Assert.Equal((byte)1, player.Drs);
        // Wire wheel order RL, RR, FL, FR.
        Assert.Equal(new[] { 21f, 21.5f, 22f, 22.5f }, player.TyrePressuresPsi);
        // Last slot proves the per-format stride: a wrong stride would read
        // garbage speed/pressures for the final car.
        Assert.Equal((ushort)100, telemetry.Cars[^1].SpeedKmh);
        Assert.Equal(23f, telemetry.Cars[^1].TyrePressuresPsi[0]);

        var status = Assert.IsType<F1CarStatusPacket>(Parse(BuildCarStatusPacket(format)));
        Assert.Equal((byte)16, status.Cars[0].VisualTyreCompound);
        Assert.Equal((byte)9, status.Cars[0].TyresAgeLaps);
        Assert.Equal((byte)8, status.Cars[^1].VisualTyreCompound);
        Assert.Equal((byte)3, status.Cars[^1].TyresAgeLaps);
    }

    [Fact]
    public void Truncated_car_telemetry_and_status_are_rejected_not_fatal()
    {
        Assert.False(F1UdpPacketParser.TryParse(BuildCarTelemetryPacket(2026)[..200], out _));
        Assert.False(F1UdpPacketParser.TryParse(BuildCarStatusPacket(2026)[..200], out _));
        Assert.False(F1UdpPacketParser.TryParse(BuildCarTelemetryPacket(2025)[..^1], out _));
    }

    [Fact]
    public void Nan_pedals_and_pressures_map_to_null_not_zero()
    {
        var session = Assert.IsType<F1SessionPacket>(Parse(BuildSessionPacket(2025, 25)));
        var participants = Assert.IsType<F1ParticipantsPacket>(Parse(BuildParticipantsPacket(2025, 25)));
        var lapData = Assert.IsType<F1LapDataPacket>(Parse(BuildLapPacket(2025, 25)));
        var telemetry = Assert.IsType<F1CarTelemetryPacket>(
            Parse(BuildCarTelemetryPacket(2025, nanPlayer: true)));

        Assert.True(F1SnapshotMapper.TryCreateSnapshot(session, participants, lapData,
            null, null, null, telemetry, null, null, null, DateTimeOffset.UtcNow, out var snapshot));
        var car = Assert.Single(snapshot!.Cars);
        Assert.Null(car.Throttle);
        Assert.Null(car.Brake);
        Assert.Null(car.TyrePressuresBar);
        Assert.Equal(287, car.SpeedKmh);
        // No Car Status packet: compound/age stay null, never invented.
        Assert.Null(car.TyreCompound);
        Assert.Null(car.TyreAgeLaps);
        Assert.Equal(57, snapshot.TotalLaps);
        Assert.Equal(TimeSpan.FromSeconds(1800), snapshot.SessionTimeRemaining);
        Assert.Equal(TimeSpan.FromSeconds(1800), snapshot.SessionElapsed);
        Assert.Empty(snapshot.PlayerLapHistory);
    }

    [Fact]
    public void Known_team_id_maps_to_name_and_unknown_stays_null()
    {
        var session = Assert.IsType<F1SessionPacket>(Parse(BuildSessionPacket(2025, 25)));
        var lapData = Assert.IsType<F1LapDataPacket>(Parse(BuildLapPacket(2025, 25)));

        var participants = Assert.IsType<F1ParticipantsPacket>(Parse(BuildParticipantsPacket(2025, 25)));
        Assert.True(F1SnapshotMapper.TryCreateSnapshot(session, participants, lapData,
            DateTimeOffset.UtcNow, out var snapshot));
        Assert.Equal("Williams", Assert.Single(snapshot!.Cars).Driver.TeamName);

        var packet = BuildParticipantsPacket(2025, 25);
        packet[33] = 99; // teamId byte of car 0 in the 2025 layout
        var unknown = Assert.IsType<F1ParticipantsPacket>(Parse(packet));
        Assert.True(F1SnapshotMapper.TryCreateSnapshot(session, unknown, lapData,
            DateTimeOffset.UtcNow, out var unknownSnapshot));
        Assert.Null(Assert.Single(unknownSnapshot!.Cars).Driver.TeamName);
    }

    [Fact]
    public void Rejects_unsupported_packet_format_and_truncated_data()
    {
        var packet = BuildSessionPacket(2025, 25);
        packet[0] = 0xE8;
        packet[1] = 0x07; // 2024 legacy format: selectable in F1 25, must parse
        Assert.True(F1UdpPacketParser.TryParse(packet, out _));

        packet[0] = 0xE6; // 2022: not emitted by F1 25
        Assert.False(F1UdpPacketParser.TryParse(packet, out _));
        Assert.False(F1UdpPacketParser.TryParse(new byte[] { 1, 2, 3 }, out _));
    }

    private static F1Packet Parse(byte[] packet)
    {
        Assert.True(F1UdpPacketParser.TryParse(packet, out var parsed));
        return parsed!;
    }

    private static byte[] BuildSessionPacket(ushort format, byte year) => Build(writer =>
    {
        WriteHeader(writer, format, year, 1);
        writer.Write((byte)0);
        writer.Write((sbyte)30);
        writer.Write((sbyte)20);
        writer.Write((byte)57);
        writer.Write((ushort)7000);
        writer.Write((byte)15); // session type: race, native deltas trusted
        writer.Write((sbyte)5);
        writer.Write((byte)0);
        writer.Write((ushort)1800); // sessionTimeLeft
        writer.Write((ushort)3600); // sessionDuration
    });

    private static byte[] BuildParticipantsPacket(ushort format, byte year) => Build(writer =>
    {
        WriteHeader(writer, format, year, 4);
        writer.Write((byte)1);
        var maxCars = format == 2026 ? 24 : 22;
        for (var i = 0; i < maxCars; i++)
        {
            writer.Write((byte)0); // AI controlled
            if (format == 2025)
            {
                writer.Write((byte)(i == 0 ? 1 : 0));
                writer.Write((byte)(i == 0 ? 2 : 0));
                writer.Write((byte)(i == 0 ? 3 : 0));
            }
            else
            {
                writer.Write((ushort)(i == 0 ? 300 : 0));
                writer.Write((ushort)(i == 0 ? 400 : 0));
                writer.Write((ushort)(i == 0 ? 500 : 0));
            }
            writer.Write((byte)0);
            writer.Write((byte)(i == 0 ? 44 : 0));
            writer.Write((byte)1);
            WriteFixedString(writer, i == 0 ? "Driver One" : "", 32);
            writer.Write((byte)1);
            writer.Write((byte)1);
            writer.Write((ushort)100);
            writer.Write((byte)1);
            writer.Write((byte)(i == 0 ? 1 : 0));
            for (var colour = 0; colour < 4; colour++)
            {
                writer.Write((byte)(i == 0 && colour == 0 ? 255 : 0));
                writer.Write((byte)0);
                writer.Write((byte)0);
            }
        }
    });

    private static byte[] BuildLapPacket(ushort format, byte year) => Build(writer =>
    {
        WriteHeader(writer, format, year, 2);
        var maxCars = format == 2026 ? 24 : 22;
        for (var i = 0; i < maxCars; i++)
        {
            writer.Write((uint)120000);
            writer.Write((uint)60000);
            writer.Write((ushort)40000);
            writer.Write((byte)0);
            writer.Write((ushort)41000);
            writer.Write((byte)0);
            writer.Write((ushort)1500);
            writer.Write((byte)0);
            writer.Write((ushort)2500);
            writer.Write((byte)0);
            writer.Write(i == 0 ? 3500f : 0f);
            writer.Write(i == 0 ? 10000f : 0f);
            writer.Write(0f);
            writer.Write((byte)(i == 0 ? 1 : 0));
            writer.Write((byte)(i == 0 ? 4 : 0));
            writer.Write((byte)0);
            writer.Write((byte)0);
            writer.Write((byte)0);
            writer.Write((byte)0);
            writer.Write((byte)0);
            writer.Write((byte)0);
            writer.Write((byte)0);
            writer.Write((byte)0);
            writer.Write((byte)0);
            writer.Write((byte)0);
            writer.Write((byte)(i == 0 ? 1 : 0));
            writer.Write((byte)4);
            writer.Write((byte)2);
            writer.Write((byte)0);
            writer.Write((ushort)0);
            writer.Write((ushort)0);
            writer.Write((byte)0);
            writer.Write(300f);
            writer.Write((byte)3);
        }
        writer.Write((byte)255);
        writer.Write((byte)255);
    });

    private static byte[] BuildCarTelemetryPacket(ushort format, bool nanPlayer = false) => Build(writer =>
    {
        WriteHeader(writer, format, 25, 6);
        var maxCars = format == 2026 ? 24 : 22;
        for (var i = 0; i < maxCars; i++)
        {
            var last = i == maxCars - 1;
            writer.Write((ushort)(i == 0 ? 287 : last ? 100 : 0));
            writer.Write(nanPlayer && i == 0 ? float.NaN : 0.5f);
            writer.Write(0f);
            writer.Write(nanPlayer && i == 0 ? float.NaN : 0.25f);
            writer.Write((byte)0);
            writer.Write((sbyte)(i == 0 ? -1 : 0));
            writer.Write((ushort)12000);
            writer.Write((byte)(i == 0 ? 1 : 0));
            writer.Write((byte)0);
            writer.Write((ushort)0);
            writer.Write(new byte[16]);
            if (format == 2026)
                writer.Write((byte)110);
            else
                writer.Write((ushort)110);
            writer.Write(nanPlayer && i == 0 ? float.NaN : last ? 23f : 21f);
            writer.Write(21.5f);
            writer.Write(22f);
            writer.Write(22.5f);
            writer.Write(new byte[4]);
        }

        writer.Write(new byte[3]);
    });

    private static byte[] BuildCarStatusPacket(ushort format) => Build(writer =>
    {
        WriteHeader(writer, format, 25, 7);
        var maxCars = format == 2026 ? 24 : 22;
        for (var i = 0; i < maxCars; i++)
        {
            var last = i == maxCars - 1;
            writer.Write(new byte[25]);
            writer.Write((byte)18);
            writer.Write((byte)(i == 0 ? 16 : last ? 8 : 0));
            writer.Write((byte)(i == 0 ? 9 : last ? 3 : 0));
            writer.Write(new byte[(format == 2026 ? 59 : 55) - 28]);
        }
    });

    private static void WriteHeader(BinaryWriter writer, ushort format, byte year, byte packetId)
    {
        writer.Write(format);
        writer.Write(year);
        writer.Write((byte)1);
        writer.Write((byte)0);
        writer.Write((byte)1);
        writer.Write(packetId);
        writer.Write((ulong)123456);
        writer.Write(12.5f);
        writer.Write((uint)10);
        writer.Write((uint)11);
        writer.Write((byte)0);
        writer.Write((byte)255);
    }

    private static void WriteFixedString(BinaryWriter writer, string value, int length)
    {
        var bytes = Encoding.UTF8.GetBytes(value);
        writer.Write(bytes);
        for (var i = bytes.Length; i < length; i++)
            writer.Write((byte)0);
    }

    private static byte[] Build(Action<BinaryWriter> write)
    {
        using var stream = new MemoryStream();
        using var writer = new BinaryWriter(stream, Encoding.UTF8, leaveOpen: true);
        write(writer);
        return stream.ToArray();
    }
}
