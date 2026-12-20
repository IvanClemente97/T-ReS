using System;
using System.Collections.Generic;
using System.IO;
using System.Text;

namespace TReS.Adapters.ACC;

public abstract record AccPacket;

public sealed record AccRegistrationResult(int ConnectionId, bool ConnectionSuccess, bool IsReadonly, string Error) : AccPacket;
public sealed record AccEntryList(int ConnectionId, IReadOnlyList<ushort> CarIndexes, IReadOnlyList<ushort> DriverIndexes) : AccPacket;
public sealed record AccDriverInfo(ushort DriverIndex, string FirstName, string LastName, string Nickname, string ShortName, byte Category);
public sealed record AccEntryListCar(
    ushort CarIndex,
    byte CarModelType,
    string TeamName,
    int RaceNumber,
    string TeamCarName,
    string DisplayName,
    byte CupCategory,
    IReadOnlyList<AccDriverInfo> Drivers) : AccPacket;
public sealed record AccLapInfo(
    int? LapTimeMilliseconds,
    ushort CarIndex,
    ushort DriverIndex,
    IReadOnlyList<int?> Splits,
    bool IsInvalid,
    bool IsValidForBest,
    bool IsOutLap,
    bool IsInLap);
public sealed record AccRealtimeUpdate(
    ushort EventIndex,
    ushort SessionIndex,
    byte SessionType,
    byte Phase,
    float SessionTimeMilliseconds,
    float SessionEndTimeMilliseconds,
    int FocusedCarIndex,
    string ActiveCameraSet,
    string ActiveCamera,
    string CurrentHudPage,
    bool IsReplayPlaying,
    ushort TimeOfDay,
    byte AmbientTemperature,
    byte TrackTemperature,
    float Clouds,
    float RainLevel,
    float Wetness,
    AccLapInfo BestSessionLap) : AccPacket;
public sealed record AccRealtimeCarUpdate(
    ushort CarIndex,
    ushort DriverIndex,
    int Gear,
    float WorldPositionX,
    float WorldPositionY,
    float Yaw,
    byte CarLocation,
    ushort SpeedKmh,
    ushort OverallPosition,
    ushort ClassPosition,
    ushort TrackPosition,
    float SplinePosition,
    ushort CompletedLaps,
    int DeltaToBestMilliseconds,
    AccLapInfo BestSessionLap,
    AccLapInfo LastLap,
    AccLapInfo CurrentLap) : AccPacket;
public sealed record AccTrackData(string TrackName, int TrackId, int TrackLengthMeters) : AccPacket;

/// <summary>Independent implementation of ACC Broadcasting API protocol v2 packet parsing.</summary>
public static class AccBroadcastingPacketParser
{
    public const byte ProtocolVersion = 2;

    public static bool TryParse(ReadOnlyMemory<byte> payload, out AccPacket? packet)
    {
        packet = null;
        try
        {
            using var stream = new MemoryStream(payload.ToArray(), writable: false);
            using var reader = new BinaryReader(stream, Encoding.UTF8, leaveOpen: true);
            if (stream.Length < 1)
                return false;

            var messageType = reader.ReadByte();
            packet = messageType switch
            {
                1 => ReadRegistrationResult(reader),
                2 => ReadRealtimeUpdate(reader),
                3 => ReadRealtimeCarUpdate(reader),
                4 => ReadEntryList(reader),
                5 => ReadTrackData(reader),
                6 => ReadEntryListCar(reader),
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

    private static AccRegistrationResult ReadRegistrationResult(BinaryReader reader)
    {
        var connectionId = reader.ReadInt32();
        var success = reader.ReadByte() > 0;
        var isReadonly = reader.ReadByte() == 0;
        return new AccRegistrationResult(connectionId, success, isReadonly, ReadString(reader));
    }

    private static AccEntryList ReadEntryList(BinaryReader reader)
    {
        var connectionId = reader.ReadInt32();
        var carCount = reader.ReadUInt16();
        var cars = new ushort[carCount];
        for (var i = 0; i < cars.Length; i++)
            cars[i] = reader.ReadUInt16();

        var driverCount = reader.ReadUInt16();
        var drivers = new ushort[driverCount];
        for (var i = 0; i < drivers.Length; i++)
            drivers[i] = reader.ReadUInt16();

        return new AccEntryList(connectionId, cars, drivers);
    }

    private static AccEntryListCar ReadEntryListCar(BinaryReader reader)
    {
        var carIndex = reader.ReadUInt16();
        var modelType = reader.ReadByte();
        var teamName = ReadString(reader);
        var raceNumber = reader.ReadInt32();
        var teamCarName = ReadString(reader);
        var displayName = ReadString(reader);
        var cupCategory = reader.ReadByte();
        var driverCount = reader.ReadByte();
        var drivers = new List<AccDriverInfo>(driverCount);

        for (var i = 0; i < driverCount; i++)
        {
            var driverIndex = reader.ReadUInt16();
            var hasInfo = reader.ReadByte() > 0;
            if (!hasInfo)
                continue;

            drivers.Add(new AccDriverInfo(
                driverIndex,
                ReadString(reader),
                ReadString(reader),
                ReadString(reader),
                ReadString(reader),
                reader.ReadByte()));
        }

        return new AccEntryListCar(carIndex, modelType, teamName, raceNumber,
            teamCarName, displayName, cupCategory, drivers);
    }

    private static AccRealtimeUpdate ReadRealtimeUpdate(BinaryReader reader)
    {
        var eventIndex = reader.ReadUInt16();
        var sessionIndex = reader.ReadUInt16();
        var sessionType = reader.ReadByte();
        var phase = reader.ReadByte();
        var sessionTime = reader.ReadSingle();
        var sessionEndTime = reader.ReadSingle();
        var focusedCarIndex = reader.ReadInt32();
        var cameraSet = ReadString(reader);
        var camera = ReadString(reader);
        var hudPage = ReadString(reader);
        var replay = reader.ReadByte() > 0;

        if (replay)
        {
            _ = reader.ReadSingle();
            _ = reader.ReadSingle();
            _ = reader.ReadInt32();
        }

        var timeOfDay = reader.ReadUInt16();
        var ambient = reader.ReadByte();
        var track = reader.ReadByte();
        var clouds = reader.ReadByte() / 10.0f;
        var rain = reader.ReadByte() / 10.0f;
        var wetness = reader.ReadByte() / 10.0f;
        var bestLap = ReadLap(reader);

        return new AccRealtimeUpdate(eventIndex, sessionIndex, sessionType, phase,
            sessionTime, sessionEndTime, focusedCarIndex, cameraSet, camera, hudPage,
            replay, timeOfDay, ambient, track, clouds, rain, wetness, bestLap);
    }

    private static AccRealtimeCarUpdate ReadRealtimeCarUpdate(BinaryReader reader)
    {
        var carIndex = reader.ReadUInt16();
        var driverIndex = reader.ReadUInt16();
        var gear = reader.ReadByte() - 2;
        var worldX = reader.ReadSingle();
        var worldY = reader.ReadSingle();
        var yaw = reader.ReadSingle();
        var carLocation = reader.ReadByte();
        var speed = reader.ReadUInt16();
        var position = reader.ReadUInt16();
        var cupPosition = reader.ReadUInt16();
        var trackPosition = reader.ReadUInt16();
        var spline = reader.ReadSingle();
        var laps = reader.ReadUInt16();
        var delta = reader.ReadInt32();
        var bestLap = ReadLap(reader);
        var lastLap = ReadLap(reader);
        var currentLap = ReadLap(reader);

        return new AccRealtimeCarUpdate(carIndex, driverIndex, gear, worldX, worldY,
            yaw, carLocation, speed, position, cupPosition, trackPosition, spline,
            laps, delta, bestLap, lastLap, currentLap);
    }

    private static AccTrackData ReadTrackData(BinaryReader reader)
    {
        _ = reader.ReadInt32();
        var trackName = ReadString(reader);
        var trackId = reader.ReadInt32();
        var trackMeters = reader.ReadInt32();

        var cameraSetCount = reader.ReadByte();
        for (var i = 0; i < cameraSetCount; i++)
        {
            _ = ReadString(reader);
            var cameraCount = reader.ReadByte();
            for (var j = 0; j < cameraCount; j++)
                _ = ReadString(reader);
        }

        var hudPageCount = reader.ReadByte();
        for (var i = 0; i < hudPageCount; i++)
            _ = ReadString(reader);

        return new AccTrackData(trackName, trackId, trackMeters);
    }

    private static AccLapInfo ReadLap(BinaryReader reader)
    {
        var lapTime = reader.ReadInt32();
        var carIndex = reader.ReadUInt16();
        var driverIndex = reader.ReadUInt16();
        var splitCount = reader.ReadByte();
        if (splitCount > 16)
            throw new InvalidDataException("ACC lap packet contains an unreasonable split count.");

        var splits = new List<int?>(Math.Max(3, (int)splitCount));
        for (var i = 0; i < splitCount; i++)
        {
            var split = reader.ReadInt32();
            splits.Add(split == int.MaxValue ? null : split);
        }

        while (splits.Count < 3)
            splits.Add(null);

        var invalid = reader.ReadByte() > 0;
        var validForBest = reader.ReadByte() > 0;
        var outLap = reader.ReadByte() > 0;
        var inLap = reader.ReadByte() > 0;

        return new AccLapInfo(
            lapTime == int.MaxValue ? null : lapTime,
            carIndex,
            driverIndex,
            splits,
            invalid,
            validForBest,
            outLap,
            inLap);
    }

    private static string ReadString(BinaryReader reader)
    {
        var length = reader.ReadUInt16();
        var bytes = reader.ReadBytes(length);
        if (bytes.Length != length)
            throw new EndOfStreamException("ACC string ended before its declared length.");
        return Encoding.UTF8.GetString(bytes);
    }
}

public static class AccBroadcastingPacketWriter
{
    public static byte[] CreateRegister(string displayName, string connectionPassword, int realtimeIntervalMilliseconds, string commandPassword)
    {
        if (realtimeIntervalMilliseconds < 0)
            throw new ArgumentOutOfRangeException(nameof(realtimeIntervalMilliseconds));

        using var stream = new MemoryStream();
        using var writer = new BinaryWriter(stream, Encoding.UTF8, leaveOpen: true);
        writer.Write((byte)1);
        writer.Write(AccBroadcastingPacketParser.ProtocolVersion);
        WriteString(writer, displayName);
        WriteString(writer, connectionPassword);
        writer.Write(realtimeIntervalMilliseconds);
        WriteString(writer, commandPassword);
        return stream.ToArray();
    }

    public static byte[] CreateRequestEntryList(int connectionId) => CreateConnectionRequest(10, connectionId);
    public static byte[] CreateRequestTrackData(int connectionId) => CreateConnectionRequest(11, connectionId);

    private static byte[] CreateConnectionRequest(byte command, int connectionId)
    {
        using var stream = new MemoryStream();
        using var writer = new BinaryWriter(stream, Encoding.UTF8, leaveOpen: true);
        writer.Write(command);
        writer.Write(connectionId);
        return stream.ToArray();
    }

    private static void WriteString(BinaryWriter writer, string value)
    {
        var bytes = Encoding.UTF8.GetBytes(value ?? string.Empty);
        if (bytes.Length > ushort.MaxValue)
            throw new ArgumentOutOfRangeException(nameof(value));
        writer.Write((ushort)bytes.Length);
        writer.Write(bytes);
    }
}
