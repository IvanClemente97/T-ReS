using System;
using System.Collections.Generic;
using System.IO;
using System.Text;

namespace TReS.Adapters.F1;

public sealed record F1PacketHeader(
    ushort PacketFormat,
    byte GameYear,
    byte GameMajorVersion,
    byte GameMinorVersion,
    byte PacketVersion,
    byte PacketId,
    ulong SessionUid,
    float SessionTime,
    uint FrameIdentifier,
    uint OverallFrameIdentifier,
    byte PlayerCarIndex,
    byte SecondaryPlayerCarIndex)
{
    public int MaximumCars => PacketFormat == 2026 ? 24 : 22;
}

public abstract record F1Packet(F1PacketHeader Header);
public sealed record F1FastestLapEventPacket(F1PacketHeader Header, string EventCode, byte? VehicleIndex, float? LapTimeSeconds) : F1Packet(Header);
public sealed record F1SessionPacket(
    F1PacketHeader Header,
    byte Weather,
    sbyte TrackTemperature,
    sbyte AirTemperature,
    byte TotalLaps,
    ushort TrackLengthMeters,
    byte SessionType,
    sbyte TrackId,
    byte Formula) : F1Packet(Header);

public sealed record F1Color(byte Red, byte Green, byte Blue)
{
    public string ToHex() => $"#{Red:X2}{Green:X2}{Blue:X2}";
}

public sealed record F1Participant(
    byte Index,
    byte AiControlled,
    ushort DriverId,
    ushort NetworkId,
    ushort TeamId,
    byte RaceNumber,
    byte Nationality,
    string Name,
    byte YourTelemetry,
    byte ShowOnlineNames,
    ushort TechLevel,
    byte Platform,
    byte NumberOfColours,
    IReadOnlyList<F1Color> LiveryColours);

public sealed record F1ParticipantsPacket(
    F1PacketHeader Header,
    byte NumberOfActiveCars,
    IReadOnlyList<F1Participant> Participants) : F1Packet(Header);

public sealed record F1LapData(
    byte Index,
    uint LastLapTimeMilliseconds,
    uint CurrentLapTimeMilliseconds,
    float LapDistanceMeters,
    float TotalDistanceMeters,
    int? DeltaToCarAheadMilliseconds,
    int? DeltaToLeaderMilliseconds,
    byte CarPosition,
    byte CurrentLapNumber,
    byte PitStatus,
    byte Sector,
    byte CurrentLapInvalid,
    byte GridPosition,
    byte DriverStatus,
    byte ResultStatus);

public sealed record F1LapDataPacket(
    F1PacketHeader Header,
    IReadOnlyList<F1LapData> Cars) : F1Packet(Header);

public sealed record F1CarMotion(
    byte Index,
    float WorldPositionX,
    float WorldPositionY,
    float WorldPositionZ);

public sealed record F1MotionPacket(
    F1PacketHeader Header,
    IReadOnlyList<F1CarMotion> Cars) : F1Packet(Header);

/// <summary>Parses the EA F1 25 (format 2025) and F1 25: 2026 Season Pack (format 2026) UDP layouts.</summary>
public static class F1UdpPacketParser
{
    public static bool TryGetPacketId(ReadOnlyMemory<byte> payload, out byte packetId)
    {
        packetId = 0;
        // Header layout: format(2) year major minor packetVersion, then packetId at offset 6.
        // Reading offset 5 would filter on PacketVersion and silently drop valid packets.
        if (payload.Length < 7)
            return false;
        packetId = payload.Span[6];
        return true;
    }

    public static bool TryParse(ReadOnlyMemory<byte> payload, out F1Packet? packet)
    {
        packet = null;
        try
        {
            using var stream = new MemoryStream(payload.ToArray(), writable: false);
            using var reader = new BinaryReader(stream, Encoding.UTF8, leaveOpen: true);
            var header = ReadHeader(reader);
            if (header.PacketFormat is not (2025 or 2026) ||
                header.GameYear is not (25 or 26))
                return false;

            packet = header.PacketId switch
            {
                0 => ReadMotion(reader, header),
                1 => ReadSession(reader, header),
                2 => ReadLapData(reader, header),
                3 => ReadEvent(reader, header),
                4 => ReadParticipants(reader, header),
                _ => null
            };
            return packet is not null;
        }
        catch (Exception ex) when (ex is EndOfStreamException or IOException or InvalidDataException or ArgumentException or OverflowException)
        {
            packet = null;
            return false;
        }
    }

    private static F1PacketHeader ReadHeader(BinaryReader reader) =>
        new(
            reader.ReadUInt16(),
            reader.ReadByte(),
            reader.ReadByte(),
            reader.ReadByte(),
            reader.ReadByte(),
            reader.ReadByte(),
            reader.ReadUInt64(),
            reader.ReadSingle(),
            reader.ReadUInt32(),
            reader.ReadUInt32(),
            reader.ReadByte(),
            reader.ReadByte());

    // Motion (PacketId 0) per the EA F1 25 / 2026 Season Pack UDP specification:
    // CarMotionData is 60 packed bytes (6 floats, 6 int16 direction components,
    // 6 floats); world position XYZ in metres is the first three floats.
    // 22 cars in format 2025 (1349 bytes total), 24 in format 2026.
    private static F1MotionPacket ReadMotion(BinaryReader reader, F1PacketHeader header)
    {
        var cars = new List<F1CarMotion>(header.MaximumCars);
        for (byte index = 0; index < header.MaximumCars; index++)
        {
            var x = reader.ReadSingle();
            var y = reader.ReadSingle();
            var z = reader.ReadSingle();
            // Skip velocity (3 floats), forward/right directions (6 int16),
            // g-forces and yaw/pitch/roll (6 floats): 48 bytes remain per car.
            var skipped = reader.ReadBytes(48);
            if (skipped.Length != 48)
                throw new EndOfStreamException("F1 motion packet is truncated.");
            cars.Add(new F1CarMotion(index, x, y, z));
        }

        return new F1MotionPacket(header, cars);
    }

    private static F1FastestLapEventPacket ReadEvent(BinaryReader reader, F1PacketHeader header)
    {
        var codeBytes = reader.ReadBytes(4);
        if (codeBytes.Length != 4)
            throw new EndOfStreamException("F1 event code is truncated.");
        var eventCode = Encoding.ASCII.GetString(codeBytes);
        if (eventCode != "FTLP")
            return new F1FastestLapEventPacket(header, eventCode, null, null);
        var vehicleIndex = reader.ReadByte();
        var lapTime = reader.ReadSingle();
        if (!float.IsFinite(lapTime) || lapTime <= 0)
            return new F1FastestLapEventPacket(header, eventCode, vehicleIndex, null);
        return new F1FastestLapEventPacket(header, eventCode, vehicleIndex, lapTime);
    }

    private static F1SessionPacket ReadSession(BinaryReader reader, F1PacketHeader header)
    {
        var weather = reader.ReadByte();
        var trackTemperature = reader.ReadSByte();
        var airTemperature = reader.ReadSByte();
        var totalLaps = reader.ReadByte();
        var trackLength = reader.ReadUInt16();
        var sessionType = reader.ReadByte();
        var trackId = reader.ReadSByte();
        var formula = reader.ReadByte();
        return new F1SessionPacket(header, weather, trackTemperature, airTemperature,
            totalLaps, trackLength, sessionType, trackId, formula);
    }

    private static F1ParticipantsPacket ReadParticipants(BinaryReader reader, F1PacketHeader header)
    {
        var activeCount = reader.ReadByte();
        if (activeCount > header.MaximumCars)
            throw new InvalidDataException("Active participant count exceeds the format grid size.");

        var participants = new List<F1Participant>(header.MaximumCars);
        for (byte index = 0; index < header.MaximumCars; index++)
        {
            var ai = reader.ReadByte();
            ushort driverId;
            ushort networkId;
            ushort teamId;

            if (header.PacketFormat == 2025)
            {
                driverId = reader.ReadByte();
                networkId = reader.ReadByte();
                teamId = reader.ReadByte();
            }
            else
            {
                driverId = reader.ReadUInt16();
                networkId = reader.ReadUInt16();
                teamId = reader.ReadUInt16();
            }

            var myTeam = reader.ReadByte();
            var raceNumber = reader.ReadByte();
            var nationality = reader.ReadByte();
            var name = ReadFixedString(reader, 32);
            var yourTelemetry = reader.ReadByte();
            var showOnlineNames = reader.ReadByte();
            var techLevel = reader.ReadUInt16();
            var platform = reader.ReadByte();
            var numberOfColours = reader.ReadByte();
            if (numberOfColours > 4)
                throw new InvalidDataException("Participant reports more than four livery colours.");

            var colours = new List<F1Color>(4);
            for (var colourIndex = 0; colourIndex < 4; colourIndex++)
                colours.Add(new F1Color(reader.ReadByte(), reader.ReadByte(), reader.ReadByte()));

            participants.Add(new F1Participant(index, ai, driverId, networkId, teamId,
                raceNumber, nationality, name, yourTelemetry, showOnlineNames,
                techLevel, platform, numberOfColours, colours));
        }

        return new F1ParticipantsPacket(header, activeCount, participants);
    }

    private static F1LapDataPacket ReadLapData(BinaryReader reader, F1PacketHeader header)
    {
        var cars = new List<F1LapData>(header.MaximumCars);
        for (byte index = 0; index < header.MaximumCars; index++)
            cars.Add(ReadCarLapData(reader, index));

        _ = reader.ReadByte(); // Time trial personal-best car index
        _ = reader.ReadByte(); // Time trial rival car index
        return new F1LapDataPacket(header, cars);
    }

    private static F1LapData ReadCarLapData(BinaryReader reader, byte index)
    {
        var lastLap = reader.ReadUInt32();
        var currentLapTime = reader.ReadUInt32(); // Current lap time
        _ = reader.ReadUInt16(); // Sector 1 milliseconds
        _ = reader.ReadByte();   // Sector 1 minutes
        _ = reader.ReadUInt16(); // Sector 2 milliseconds
        _ = reader.ReadByte();   // Sector 2 minutes
        var deltaAheadMs = reader.ReadUInt16();
        var deltaAheadMinutes = reader.ReadByte();
        var deltaLeaderMs = reader.ReadUInt16();
        var deltaLeaderMinutes = reader.ReadByte();
        var lapDistance = reader.ReadSingle();
        var totalDistance = reader.ReadSingle();
        _ = reader.ReadSingle(); // Safety car delta
        var position = reader.ReadByte();
        var currentLap = reader.ReadByte();
        var pitStatus = reader.ReadByte();
        _ = reader.ReadByte(); // Number of pit stops
        var sector = reader.ReadByte();
        var lapInvalid = reader.ReadByte();
        _ = reader.ReadByte(); // Penalties
        _ = reader.ReadByte(); // Total warnings
        _ = reader.ReadByte(); // Corner-cutting warnings
        _ = reader.ReadByte(); // Unserved drive-through penalties
        _ = reader.ReadByte(); // Unserved stop-go penalties
        var gridPosition = reader.ReadByte();
        var driverStatus = reader.ReadByte();
        var resultStatus = reader.ReadByte();
        _ = reader.ReadByte(); // Pit-lane timer active
        _ = reader.ReadUInt16(); // Pit-lane time
        _ = reader.ReadUInt16(); // Pit-stop timer
        _ = reader.ReadByte(); // Pit-stop penalty flag
        _ = reader.ReadSingle(); // Fastest speed trap
        _ = reader.ReadByte(); // Lap of fastest speed trap

        return new F1LapData(
            index,
            lastLap,
            currentLapTime,
            lapDistance,
            totalDistance,
            CombineDelta(deltaAheadMs, deltaAheadMinutes),
            CombineDelta(deltaLeaderMs, deltaLeaderMinutes),
            position,
            currentLap,
            pitStatus,
            sector,
            lapInvalid,
            gridPosition,
            driverStatus,
            resultStatus);
    }

    private static int? CombineDelta(ushort milliseconds, byte minutes)
    {
        if (milliseconds == ushort.MaxValue || minutes == byte.MaxValue)
            return null;
        return checked((minutes * 60_000) + milliseconds);
    }

    private static string ReadFixedString(BinaryReader reader, int length)
    {
        var bytes = reader.ReadBytes(length);
        if (bytes.Length != length)
            throw new EndOfStreamException("Participant name is truncated.");
        var terminator = Array.IndexOf(bytes, (byte)0);
        var actualLength = terminator >= 0 ? terminator : bytes.Length;
        return Encoding.UTF8.GetString(bytes, 0, actualLength);
    }
}
