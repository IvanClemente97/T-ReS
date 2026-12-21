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

/// <summary>
/// One Event packet (PacketId 3, 45 B in every format 2023-2026): the
/// four-letter code plus the union detail fields that apply to that code.
/// Fields that do not apply to the code stay null; unknown codes are kept
/// verbatim so history never loses an event the game sent.
/// </summary>
public sealed record F1EventPacket(F1PacketHeader Header, string EventCode) : F1Packet(Header)
{
    public byte? VehicleIndex { get; init; }
    public byte? OtherVehicleIndex { get; init; }
    public float? LapTimeSeconds { get; init; }
    public byte? Reason { get; init; }
    public byte? PenaltyType { get; init; }
    public byte? InfringementType { get; init; }
    public byte? PenaltyTimeSeconds { get; init; }
    public byte? LapNumber { get; init; }
    public byte? PlacesGained { get; init; }
    public float? SpeedKmh { get; init; }
    public byte? NumLights { get; init; }
    public float? StopTimeSeconds { get; init; }
    public byte? SafetyCarType { get; init; }
    public byte? SafetyCarEventType { get; init; }
}

/// <summary>One FinalClassificationData entry. Stride 45 B in 2023, 46 B from 2024 (m_resultReason added).</summary>
public sealed record F1FinalClassificationData(
    byte Index,
    byte Position,
    byte NumLaps,
    byte GridPosition,
    byte Points,
    byte NumPitStops,
    byte ResultStatus,
    byte? ResultReason,
    uint BestLapTimeMilliseconds,
    double TotalRaceTimeSeconds,
    byte PenaltiesTimeSeconds,
    byte NumPenalties,
    byte NumTyreStints,
    IReadOnlyList<byte> TyreStintsActual,
    IReadOnlyList<byte> TyreStintsVisual,
    IReadOnlyList<byte> TyreStintsEndLaps);

public sealed record F1FinalClassificationPacket(
    F1PacketHeader Header,
    byte NumberOfCars,
    IReadOnlyList<F1FinalClassificationData> Cars) : F1Packet(Header);

/// <summary>One TyreSetData entry (10 B).</summary>
public sealed record F1TyreSetData(
    byte ActualCompound,
    byte VisualCompound,
    byte WearPercent,
    byte Available,
    byte RecommendedSession,
    byte LifeSpanLaps,
    byte UsableLifeLaps,
    short LapDeltaMilliseconds,
    byte Fitted);

/// <summary>Tyre Sets packet (PacketId 12, 231 B): cycles through cars like Session History.</summary>
public sealed record F1TyreSetsPacket(
    F1PacketHeader Header,
    byte CarIndex,
    IReadOnlyList<F1TyreSetData> Sets,
    byte FittedIndex) : F1Packet(Header);
public sealed record F1SessionPacket(
    F1PacketHeader Header,
    byte Weather,
    sbyte TrackTemperature,
    sbyte AirTemperature,
    byte TotalLaps,
    ushort TrackLengthMeters,
    byte SessionType,
    sbyte TrackId,
    byte Formula) : F1Packet(Header)
{
    /// <summary>m_sessionTimeLeft, seconds; null when constructed without it.</summary>
    public ushort? SessionTimeLeftSeconds { get; init; }

    /// <summary>m_sessionDuration, seconds; null when constructed without it.</summary>
    public ushort? SessionDurationSeconds { get; init; }

    /// <summary>Highest marshal-zone flag (1 green, 2 blue, 3 yellow, 4 red); null when unread.</summary>
    public sbyte? MarshalFlag { get; init; }

    /// <summary>m_safetyCarStatus: 0 none, 1 full SC, 2 virtual SC, 3 formation lap.</summary>
    public byte? SafetyCarStatus { get; init; }
}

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
    byte ResultStatus)
{
    /// <summary>Current-lap sector 1 time (minutes part + ms part); null when not set yet.</summary>
    public int? Sector1Milliseconds { get; init; }

    /// <summary>Current-lap sector 2 time (minutes part + ms part); null when not set yet.</summary>
    public int? Sector2Milliseconds { get; init; }

    /// <summary>m_numPitStops: pit stops made so far.</summary>
    public byte NumPitStops { get; init; }
}

public sealed record F1LapDataPacket(
    F1PacketHeader Header,
    IReadOnlyList<F1LapData> Cars) : F1Packet(Header);

public sealed record F1CarMotion(
    byte Index,
    float WorldPositionX,
    float WorldPositionY,
    float WorldPositionZ)
{
    /// <summary>G forces in G. Format 2026 sends them quantised int16 (divide by 1000).</summary>
    public float? GForceLateral { get; init; }
    public float? GForceLongitudinal { get; init; }
    public float? GForceVertical { get; init; }
}

public sealed record F1MotionPacket(
    F1PacketHeader Header,
    IReadOnlyList<F1CarMotion> Cars) : F1Packet(Header);

/// <summary>One LapHistoryData entry (14 B in every format 2023-2026).</summary>
public sealed record F1LapHistoryEntry(
    uint LapTimeMilliseconds,
    int? Sector1Milliseconds,
    int? Sector2Milliseconds,
    int? Sector3Milliseconds,
    byte LapValidBitFlags);

public sealed record F1SessionHistoryPacket(
    F1PacketHeader Header,
    byte CarIndex,
    uint? BestLapTimeMilliseconds) : F1Packet(Header)
{
    /// <summary>m_numLaps: laps in the data, including the current partial lap.</summary>
    public byte NumLaps { get; init; }

    /// <summary>
    /// Completed laps (lap time &gt; 0) among the first m_numLaps entries, in
    /// chronological order. The current partial lap has no lap time yet and
    /// is excluded; entries past m_numLaps are stale slots and are excluded.
    /// </summary>
    public IReadOnlyList<F1LapHistoryEntry> CompletedLaps { get; init; } = Array.Empty<F1LapHistoryEntry>();

    /// <summary>Tyre stints (end lap 255 = current stint), chronological.</summary>
    public IReadOnlyList<F1TyreStintEntry> TyreStints { get; init; } = Array.Empty<F1TyreStintEntry>();
}

/// <summary>One TyreStintHistoryData entry (3 B) at the tail of Session History.</summary>
public sealed record F1TyreStintEntry(byte EndLap, byte ActualCompound, byte VisualCompound);

/// <summary>
/// One CarTelemetryData entry. TyrePressuresPsi keeps the wire wheel order
/// RL, RR, FL, FR (spec FAQ); the mapper reorders to FL, FR, RL, RR in bar.
/// </summary>
public sealed record F1CarTelemetryData(
    byte Index,
    ushort SpeedKmh,
    float Throttle,
    float Brake,
    sbyte Gear,
    byte Drs,
    IReadOnlyList<float> TyrePressuresPsi)
{
    /// <summary>m_steer, -1..1.</summary>
    public float Steering { get; init; }

    /// <summary>Temperatures °C in wire wheel order RL, RR, FL, FR.</summary>
    public IReadOnlyList<int> BrakeTempsC { get; init; } = Array.Empty<int>();
    public IReadOnlyList<int> TyreSurfaceTempsC { get; init; } = Array.Empty<int>();
    public IReadOnlyList<int> TyreInnerTempsC { get; init; } = Array.Empty<int>();
}

/// <summary>One CarDamageData entry: only tyre wear is consumed. Wire order RL, RR, FL, FR.</summary>
public sealed record F1CarDamageData(byte Index, IReadOnlyList<float> TyreWearPercent);

public sealed record F1CarDamagePacket(
    F1PacketHeader Header,
    IReadOnlyList<F1CarDamageData> Cars) : F1Packet(Header);

public sealed record F1CarTelemetryPacket(
    F1PacketHeader Header,
    IReadOnlyList<F1CarTelemetryData> Cars) : F1Packet(Header);

/// <summary>One CarStatusData entry: only the fields T-ReS MS consumes.</summary>
public sealed record F1CarStatusData(
    byte Index,
    byte ActualTyreCompound,
    byte VisualTyreCompound,
    byte TyresAgeLaps)
{
    /// <summary>m_frontBrakeBias (percent), live-adjustable in the car.</summary>
    public byte FrontBrakeBias { get; init; }

    /// <summary>m_fuelInTank (kg).</summary>
    public float FuelInTank { get; init; }

    /// <summary>m_fuelRemainingLaps: laps of fuel left at current usage.</summary>
    public float FuelRemainingLaps { get; init; }
}

public sealed record F1CarStatusPacket(
    F1PacketHeader Header,
    IReadOnlyList<F1CarStatusData> Cars) : F1Packet(Header);

/// <summary>
/// One CarSetupData entry. TyrePressuresPsi keeps the wire wheel order
/// RL, RR, FL, FR; the mapper reorders to FL, FR,
/// RL, RR. EngineBraking is null in format 2023 (field added in F1 24).
/// </summary>
public sealed record F1CarSetupData(
    byte Index,
    byte FrontWing,
    byte RearWing,
    byte OnThrottle,
    byte OffThrottle,
    float FrontCamber,
    float RearCamber,
    float FrontToe,
    float RearToe,
    byte FrontSuspension,
    byte RearSuspension,
    byte FrontAntiRollBar,
    byte RearAntiRollBar,
    byte FrontSuspensionHeight,
    byte RearSuspensionHeight,
    byte BrakePressure,
    byte BrakeBias,
    byte? EngineBraking,
    IReadOnlyList<float> TyrePressuresPsi,
    byte Ballast,
    float FuelLoad);

public sealed record F1CarSetupsPacket(
    F1PacketHeader Header,
    IReadOnlyList<F1CarSetupData> Cars,
    float NextFrontWingValue) : F1Packet(Header);

/// <summary>
/// Parses every UDP format F1 25 can emit: its native 2025 layout, the legacy
/// 2024/2023 layouts selectable in the game menus, and the 2026 Season Pack
/// layout (plus its legacy 2025/2024). The layout is chosen from
/// m_packetFormat alone: m_gameYear is the game's year (25 even when a legacy
/// format is selected) and m_packetVersion is 1 for these packet types in
/// every format, so neither discriminates the layout.
/// Layouts per the official EA UDP specifications for F1 23/24/25 and the
/// F1 25: 2026 Season Pack.
/// </summary>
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

    public static bool TryParse(ReadOnlyMemory<byte> payload, out F1Packet? packet) =>
        TryParse(payload, out packet, out _);

    public static bool TryParse(ReadOnlyMemory<byte> payload, out F1Packet? packet, out string? rejectionReason)
    {
        packet = null;
        rejectionReason = null;
        if (payload.Length < 29)
        {
            rejectionReason = $"datagrama de {payload.Length} B, menor que la cabecera de 29 B";
            return false;
        }

        try
        {
            using var stream = new MemoryStream(payload.ToArray(), writable: false);
            using var reader = new BinaryReader(stream, Encoding.UTF8, leaveOpen: true);
            var header = ReadHeader(reader);
            if (header.PacketFormat is not (2023 or 2024 or 2025 or 2026))
            {
                rejectionReason = $"formato UDP {header.PacketFormat} no soportado (el juego debe usar 2023-2026)";
                return false;
            }

            packet = header.PacketId switch
            {
                0 => ReadMotion(reader, header),
                1 => ReadSession(reader, header),
                2 => ReadLapData(reader, header),
                3 => ReadEvent(reader, header),
                8 => ReadFinalClassification(reader, header),
                12 => ReadTyreSets(reader, header),
                4 => ReadParticipants(reader, header),
                5 => ReadCarSetups(reader, header),
                6 => ReadCarTelemetry(reader, header),
                7 => ReadCarStatus(reader, header),
                10 => ReadCarDamage(reader, header),
                11 => ReadSessionHistory(reader, header),
                _ => null
            };
            if (packet is null)
                rejectionReason = $"PacketId {header.PacketId} no usado por T-ReS MS";
            return packet is not null;
        }
        catch (Exception ex) when (ex is EndOfStreamException or IOException or InvalidDataException or ArgumentException or OverflowException)
        {
            packet = null;
            rejectionReason = $"paquete truncado o inválido para su formato ({ex.GetType().Name})";
            return false;
        }
    }

    /// <summary>Expected datagram size for the packet types T-ReS MS reads, per format; null when unknown.</summary>
    public static int? ExpectedSize(ushort packetFormat, byte packetId)
    {
        var cars = packetFormat == 2026 ? 24 : 22;
        return packetId switch
        {
            // Motion: 60 B/car up to 2025, 54 B/car in 2026 (g-forces became
            // quantised int16). Reading 2026 Motion with the old 60 B stride
            // demanded 1469 B from a 1325 B datagram and rejected every
            // packet, which is exactly how a real 2026 session lost its map
            // while classification (same LapData/Participants layouts) lived.
            0 => 29 + cars * (packetFormat == 2026 ? 54 : 60),
            1 => packetFormat switch { 2023 => 644, 2026 => 926, _ => 753 },
            2 => 29 + cars * (packetFormat == 2023 ? 50 : 57) + 2,
            4 => packetFormat switch
            {
                2023 => 30 + 22 * 58,
                2024 => 30 + 22 * 60,
                2026 => 30 + 24 * 60,
                _ => 30 + 22 * 57
            },
            // CarTelemetry: 60 B/car in 2023-2025 (1352 B), 59 B/car in 2026
            // (1448 B, 24 cars) because m_engineTemperature shrank from
            // uint16 to uint8, shifting m_tyresPressure one byte earlier.
            6 => 29 + cars * (packetFormat == 2026 ? 59 : 60) + 3,
            // CarStatus: 55 B/car in 2023-2025 (1239 B), 59 B/car in 2026
            // (1445 B, 24 cars) because m_ersHarvestedLimitPerLap (float)
            // was added before m_ersDeployedThisLap. The tyre fields sit
            // before that addition, at the same offsets in every format.
            7 => 29 + cars * (packetFormat == 2026 ? 59 : 55),
            // Car Setups: 50 B/car from 2024 (m_engineBraking added in
            // F1 24), 49 B/car in 2023, plus the 4 B next-front-wing
            // trailer. 2023: 1111 B, 2024/2025: 1133 B, 2026: 1233 B
            // (24 cars).
            5 => 29 + cars * (packetFormat == 2023 ? 49 : 50) + 4,
            // Car Damage: 46 B/car from 2024 (tyre blisters added),
            // 42 B/car in 2023. 2023: 953 B, 2024/2025: 1041 B,
            // 2026: 1133 B (24 cars). Tyre wear is the first field in
            // every format, so only the stride changes.
            10 => 29 + cars * (packetFormat == 2023 ? 42 : 46),
            11 => 1460,
            // Event: header + 4 B code + 12 B union detail, every format.
            3 => 45,
            // Final Classification: numCars + entries of 45 B (2023) or
            // 46 B (from 2024, m_resultReason). 2023: 1020 B,
            // 2024/2025: 1042 B, 2026: 1134 B (24 cars).
            8 => 30 + cars * (packetFormat == 2023 ? 45 : 46),
            // Tyre Sets: carIdx + 20 sets of 10 B + fittedIdx.
            12 => 231,
            _ => null
        };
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

    // Motion (PacketId 0): world position XYZ in metres is the first three
    // floats of each car in every format; what changes is the stride:
    // 60 packed bytes/car in 2023-2025 (1349 B total, 22 cars) and 54 in
    // 2026 (1325 B total, 24 cars; g-forces became quantised int16).
    private static F1MotionPacket ReadMotion(BinaryReader reader, F1PacketHeader header)
    {
        var stride = header.PacketFormat == 2026 ? 54 : 60;
        var cars = new List<F1CarMotion>(header.MaximumCars);
        for (byte index = 0; index < header.MaximumCars; index++)
        {
            var x = reader.ReadSingle();
            var y = reader.ReadSingle();
            var z = reader.ReadSingle();
            SkipExact(reader, 12); // World velocity XYZ
            SkipExact(reader, 12); // Forward/right direction int16 x6
            float gLateral, gLongitudinal, gVertical;
            if (header.PacketFormat == 2026)
            {
                // Quantised int16: divide by 1000 to get G.
                gLateral = reader.ReadInt16() / 1000f;
                gLongitudinal = reader.ReadInt16() / 1000f;
                gVertical = reader.ReadInt16() / 1000f;
            }
            else
            {
                gLateral = reader.ReadSingle();
                gLongitudinal = reader.ReadSingle();
                gVertical = reader.ReadSingle();
            }

            SkipExact(reader, stride - 12 - 12 - 12 - (header.PacketFormat == 2026 ? 6 : 12));
            cars.Add(new F1CarMotion(index, x, y, z)
            {
                GForceLateral = float.IsFinite(gLateral) ? gLateral : null,
                GForceLongitudinal = float.IsFinite(gLongitudinal) ? gLongitudinal : null,
                GForceVertical = float.IsFinite(gVertical) ? gVertical : null
            });
        }

        return new F1MotionPacket(header, cars);
    }

    // Session History (PacketId 11) cycles through cars, one packet per car:
    // carIdx, numLaps, numTyreStints, bestLapTimeLapNum (1-based, 0 = none),
    // best sector lap numbers, then 100 LapHistoryData entries of 14 bytes
    // whose first field is the lap time. Only the best lap is needed here:
    // it is what lets practice/qualifying show gaps when LapData deltas are
    // sent as the 65535/255 sentinel.
    private static F1SessionHistoryPacket ReadSessionHistory(BinaryReader reader, F1PacketHeader header)
    {
        var carIndex = reader.ReadByte();
        var numLaps = reader.ReadByte(); // Num laps including current partial lap
        var numTyreStints = reader.ReadByte(); // Num tyre stints
        var bestLapNumber = reader.ReadByte();
        _ = reader.ReadBytes(3); // Best sector lap numbers
        uint? bestLap = null;
        var completed = new List<F1LapHistoryEntry>();
        for (var lap = 1; lap <= 100; lap++)
        {
            // LapHistoryData (14 B): lapTime, sector1/2/3 (ms part + minutes
            // part each), lapValidBitFlags (0x01 lap, 0x02/0x04/0x08 sectors).
            var lapTime = reader.ReadUInt32();
            var sector1 = CombineSector(reader.ReadUInt16(), reader.ReadByte());
            var sector2 = CombineSector(reader.ReadUInt16(), reader.ReadByte());
            var sector3 = CombineSector(reader.ReadUInt16(), reader.ReadByte());
            var validFlags = reader.ReadByte();
            if (lap == bestLapNumber && lapTime > 0)
                bestLap = lapTime;
            // Only the first m_numLaps entries are data; the current partial
            // lap (last of them) still has lapTime 0 and drops out here.
            if (lap <= numLaps && lapTime > 0)
            {
                completed.Add(new F1LapHistoryEntry(
                    lapTime,
                    (validFlags & 0x02) != 0 ? sector1 : null,
                    (validFlags & 0x04) != 0 ? sector2 : null,
                    (validFlags & 0x08) != 0 ? sector3 : null,
                    validFlags));
            }
        }

        var stints = new List<F1TyreStintEntry>();
        for (var stint = 0; stint < 8; stint++)
        {
            var endLap = reader.ReadByte();
            var actual = reader.ReadByte();
            var visual = reader.ReadByte();
            if (stint < numTyreStints)
                stints.Add(new F1TyreStintEntry(endLap, actual, visual));
        }

        return new F1SessionHistoryPacket(header, carIndex, bestLap)
        {
            NumLaps = numLaps,
            CompletedLaps = completed,
            TyreStints = stints
        };
    }

    // Car Setups (PacketId 5): the full garage setup per car. Only the
    // player's setup is trustworthy (the game blanks other players in
    // multiplayer), so the mapper exposes just that one; the packet is
    // still parsed whole so a truncated datagram is rejected, not
    // half-applied. Stride: 49 B/car in 2023, 50 B/car from 2024 when
    // m_engineBraking was added between brake bias and tyre pressures.
    private static F1CarSetupsPacket ReadCarSetups(BinaryReader reader, F1PacketHeader header)
    {
        var cars = new List<F1CarSetupData>(header.MaximumCars);
        for (byte index = 0; index < header.MaximumCars; index++)
        {
            var frontWing = reader.ReadByte();
            var rearWing = reader.ReadByte();
            var onThrottle = reader.ReadByte();
            var offThrottle = reader.ReadByte();
            var frontCamber = reader.ReadSingle();
            var rearCamber = reader.ReadSingle();
            var frontToe = reader.ReadSingle();
            var rearToe = reader.ReadSingle();
            var frontSuspension = reader.ReadByte();
            var rearSuspension = reader.ReadByte();
            var frontAntiRollBar = reader.ReadByte();
            var rearAntiRollBar = reader.ReadByte();
            var frontHeight = reader.ReadByte();
            var rearHeight = reader.ReadByte();
            var brakePressure = reader.ReadByte();
            var brakeBias = reader.ReadByte();
            byte? engineBraking = header.PacketFormat == 2023 ? null : reader.ReadByte();
            var pressures = new float[4];
            for (var wheel = 0; wheel < 4; wheel++)
                pressures[wheel] = reader.ReadSingle(); // PSI, wire order RL, RR, FL, FR
            var ballast = reader.ReadByte();
            var fuelLoad = reader.ReadSingle();
            cars.Add(new F1CarSetupData(
                index, frontWing, rearWing, onThrottle, offThrottle,
                frontCamber, rearCamber, frontToe, rearToe,
                frontSuspension, rearSuspension, frontAntiRollBar, rearAntiRollBar,
                frontHeight, rearHeight, brakePressure, brakeBias, engineBraking,
                pressures, ballast, fuelLoad));
        }

        var nextFrontWing = reader.ReadSingle();
        return new F1CarSetupsPacket(header, cars, nextFrontWing);
    }

    // Car Telemetry (PacketId 6): speed/throttle/brake/gear/DRS sit at the
    // same offsets in every format; what changes in 2026 is the stride
    // (59 B/car, m_engineTemperature uint8) and therefore the offset of
    // m_tyresPressure within each car (39 instead of 40). Trailer after the
    // car array: mfdPanelIndex, mfdPanelIndexSecondaryPlayer, suggestedGear.
    private static F1CarTelemetryPacket ReadCarTelemetry(BinaryReader reader, F1PacketHeader header)
    {
        var cars = new List<F1CarTelemetryData>(header.MaximumCars);
        for (byte index = 0; index < header.MaximumCars; index++)
        {
            var speed = reader.ReadUInt16();
            var throttle = reader.ReadSingle();
            var steering = reader.ReadSingle();
            var brake = reader.ReadSingle();
            _ = reader.ReadByte();   // Clutch
            var gear = reader.ReadSByte();
            _ = reader.ReadUInt16(); // Engine RPM
            var drs = reader.ReadByte();
            _ = reader.ReadByte();   // Rev lights percent
            _ = reader.ReadUInt16(); // Rev lights bit value
            var brakeTemps = new int[4];
            for (var wheel = 0; wheel < 4; wheel++)
                brakeTemps[wheel] = reader.ReadUInt16();
            var surfaceTemps = new int[4];
            for (var wheel = 0; wheel < 4; wheel++)
                surfaceTemps[wheel] = reader.ReadByte();
            var innerTemps = new int[4];
            for (var wheel = 0; wheel < 4; wheel++)
                innerTemps[wheel] = reader.ReadByte();
            if (header.PacketFormat == 2026)
                _ = reader.ReadByte();   // Engine temperature (uint8 in 2026)
            else
                _ = reader.ReadUInt16(); // Engine temperature (uint16 up to 2025)
            var pressures = new float[4];
            for (var wheel = 0; wheel < 4; wheel++)
                pressures[wheel] = reader.ReadSingle(); // PSI, wire order RL, RR, FL, FR
            SkipExact(reader, 4); // Surface type[4]
            cars.Add(new F1CarTelemetryData(index, speed, throttle, brake, gear, drs, pressures)
            {
                Steering = float.IsFinite(steering) ? Math.Clamp(steering, -1f, 1f) : 0f,
                BrakeTempsC = brakeTemps,
                TyreSurfaceTempsC = surfaceTemps,
                TyreInnerTempsC = innerTemps
            });
        }

        SkipExact(reader, 3); // MFD panel indices + suggested gear
        return new F1CarTelemetryPacket(header, cars);
    }

    // Car Status (PacketId 7): the tyre compound/age fields are at offsets
    // 25/26/27 within each car in every format. The stride grows in 2026
    // (55 -> 59 B/car) only because of a float added after them, so the
    // tail is skipped by stride instead of being read field by field.
    private static F1CarStatusPacket ReadCarStatus(BinaryReader reader, F1PacketHeader header)
    {
        var stride = header.PacketFormat == 2026 ? 59 : 55;
        var cars = new List<F1CarStatusData>(header.MaximumCars);
        for (byte index = 0; index < header.MaximumCars; index++)
        {
            // Layout before the tyre fields is identical in every format:
            // traction, ABS, fuel mix, front brake bias, pit limiter,
            // fuel in tank/capacity/remaining laps, RPM, gears, DRS.
            SkipExact(reader, 3); // Traction control, ABS, fuel mix
            var frontBrakeBias = reader.ReadByte();
            _ = reader.ReadByte(); // Pit limiter
            var fuelInTank = reader.ReadSingle();
            _ = reader.ReadSingle(); // Fuel capacity
            var fuelRemainingLaps = reader.ReadSingle();
            SkipExact(reader, 8); // Max/idle RPM, max gears, DRS allowed + distance
            var actualCompound = reader.ReadByte();
            var visualCompound = reader.ReadByte();
            var tyresAgeLaps = reader.ReadByte();
            SkipExact(reader, stride - 28);
            cars.Add(new F1CarStatusData(index, actualCompound, visualCompound, tyresAgeLaps)
            {
                FrontBrakeBias = frontBrakeBias,
                FuelInTank = fuelInTank,
                FuelRemainingLaps = fuelRemainingLaps
            });
        }

        return new F1CarStatusPacket(header, cars);
    }

    // Car Damage (PacketId 10): m_tyresWear[4] float percent is the first
    // field of each car in every format; the rest (damage, blisters from
    // 2024, engine wear) is skipped by stride. Stride 42 B/car in 2023,
    // 46 B/car from 2024.
    private static F1CarDamagePacket ReadCarDamage(BinaryReader reader, F1PacketHeader header)
    {
        var stride = header.PacketFormat == 2023 ? 42 : 46;
        var cars = new List<F1CarDamageData>(header.MaximumCars);
        for (byte index = 0; index < header.MaximumCars; index++)
        {
            var wear = new float[4];
            for (var wheel = 0; wheel < 4; wheel++)
                wear[wheel] = reader.ReadSingle(); // percent, wire order RL, RR, FL, FR
            SkipExact(reader, stride - 16);
            cars.Add(new F1CarDamageData(index, wear));
        }

        return new F1CarDamagePacket(header, cars);
    }

    private static void SkipExact(BinaryReader reader, int count)
    {
        var skipped = reader.ReadBytes(count);
        if (skipped.Length != count)
            throw new EndOfStreamException("F1 packet is truncated.");
    }

    // Event (PacketId 3): 45 B in every format 2023-2026. The detail union
    // is 12 B; only the fields of the received code are interpreted, the
    // rest of the union is skipped so a truncated datagram is rejected.
    private static F1EventPacket ReadEvent(BinaryReader reader, F1PacketHeader header)
    {
        var codeBytes = reader.ReadBytes(4);
        if (codeBytes.Length != 4)
            throw new EndOfStreamException("F1 event code is truncated.");
        var eventCode = Encoding.ASCII.GetString(codeBytes);
        var detail = reader.ReadBytes(12);
        if (detail.Length != 12)
            throw new EndOfStreamException("F1 event detail is truncated.");

        float Single(int offset) => BitConverter.ToSingle(detail, offset);
        F1EventPacket packet = new(header, eventCode);
        return eventCode switch
        {
            "FTLP" => packet with
            {
                VehicleIndex = detail[0],
                LapTimeSeconds = Single(1) is float lap && float.IsFinite(lap) && lap > 0 ? lap : null
            },
            "RTMT" => packet with { VehicleIndex = detail[0], Reason = detail[1] },
            "DRSD" => packet with { Reason = detail[0] },
            "TMPT" or "RCWN" or "DTSV" => packet with { VehicleIndex = detail[0] },
            "PENA" => packet with
            {
                PenaltyType = detail[0],
                InfringementType = detail[1],
                VehicleIndex = detail[2],
                OtherVehicleIndex = detail[3],
                PenaltyTimeSeconds = detail[4],
                LapNumber = detail[5],
                PlacesGained = detail[6]
            },
            "SPTP" => packet with
            {
                VehicleIndex = detail[0],
                SpeedKmh = Single(1) is float speed && float.IsFinite(speed) && speed > 0 ? speed : null
            },
            "STLG" => packet with { NumLights = detail[0] },
            "SGSV" => packet with
            {
                VehicleIndex = detail[0],
                StopTimeSeconds = Single(1) is float stop && float.IsFinite(stop) && stop >= 0 ? stop : null
            },
            "OVTK" or "COLL" => packet with { VehicleIndex = detail[0], OtherVehicleIndex = detail[1] },
            "SCAR" => packet with { SafetyCarType = detail[0], SafetyCarEventType = detail[1] },
            // SSTA, SEND, DRSE, CHQF, LGOT, RDFL, FLBK, BUTN and any future
            // code: kept verbatim with no detail interpretation.
            _ => packet
        };
    }

    // Final Classification (PacketId 8): numCars + one entry per grid slot.
    // Entry stride 45 B in 2023, 46 B from 2024 when m_resultReason was
    // added after m_resultStatus. Sent on the results screen, repeatedly.
    private static F1FinalClassificationPacket ReadFinalClassification(
        BinaryReader reader, F1PacketHeader header)
    {
        var numberOfCars = reader.ReadByte();
        if (numberOfCars > header.MaximumCars)
            throw new InvalidDataException("Final classification car count exceeds the format grid size.");
        var cars = new List<F1FinalClassificationData>(header.MaximumCars);
        for (byte index = 0; index < header.MaximumCars; index++)
        {
            var position = reader.ReadByte();
            var numLaps = reader.ReadByte();
            var gridPosition = reader.ReadByte();
            var points = reader.ReadByte();
            var numPitStops = reader.ReadByte();
            var resultStatus = reader.ReadByte();
            byte? resultReason = header.PacketFormat == 2023 ? null : reader.ReadByte();
            var bestLap = reader.ReadUInt32();
            var totalRaceTime = reader.ReadDouble();
            var penaltiesTime = reader.ReadByte();
            var numPenalties = reader.ReadByte();
            var numTyreStints = reader.ReadByte();
            var stintsActual = reader.ReadBytes(8);
            var stintsVisual = reader.ReadBytes(8);
            var stintsEndLaps = reader.ReadBytes(8);
            if (stintsActual.Length != 8 || stintsVisual.Length != 8 || stintsEndLaps.Length != 8)
                throw new EndOfStreamException("F1 final classification is truncated.");
            cars.Add(new F1FinalClassificationData(
                index, position, numLaps, gridPosition, points, numPitStops,
                resultStatus, resultReason, bestLap,
                double.IsFinite(totalRaceTime) ? totalRaceTime : 0,
                penaltiesTime, numPenalties, numTyreStints,
                stintsActual, stintsVisual, stintsEndLaps));
        }

        return new F1FinalClassificationPacket(header, numberOfCars, cars);
    }

    // Tyre Sets (PacketId 12): 231 B in every format. Cycles through cars;
    // 20 sets of 10 B plus the fitted-set index.
    private static F1TyreSetsPacket ReadTyreSets(BinaryReader reader, F1PacketHeader header)
    {
        var carIndex = reader.ReadByte();
        var sets = new List<F1TyreSetData>(20);
        for (var index = 0; index < 20; index++)
        {
            sets.Add(new F1TyreSetData(
                reader.ReadByte(), reader.ReadByte(), reader.ReadByte(),
                reader.ReadByte(), reader.ReadByte(), reader.ReadByte(),
                reader.ReadByte(), reader.ReadInt16(), reader.ReadByte()));
        }

        var fittedIndex = reader.ReadByte();
        return new F1TyreSetsPacket(header, carIndex, sets, fittedIndex);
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
        // m_sessionTimeLeft / m_sessionDuration (uint16 seconds each) follow
        // m_formula at the same offset in every format 2023-2026, even though
        // the tail of the Session packet differs per format.
        var sessionTimeLeft = reader.ReadUInt16();
        var sessionDuration = reader.ReadUInt16();
        // Marshal zones + safety car status sit at the same offset in every
        // format 2023-2026: pit speed limit, paused, spectating, spectator
        // index, SLI pro, zone count, then 21 zones of (float start,
        // int8 flag), then m_safetyCarStatus. Reading them is best-effort:
        // a short tail leaves flag unknown instead of rejecting the packet.
        sbyte? marshalFlag = null;
        byte? safetyCarStatus = null;
        try
        {
            SkipExact(reader, 5);
            var zoneCount = reader.ReadByte();
            sbyte highest = 0;
            for (var zone = 0; zone < 21; zone++)
            {
                _ = reader.ReadSingle();
                var flag = reader.ReadSByte();
                if (zone < zoneCount && flag > highest)
                    highest = flag;
            }

            marshalFlag = highest;
            safetyCarStatus = reader.ReadByte();
        }
        catch (EndOfStreamException)
        {
            // Flag/meteo detail only; the session itself is already read.
        }

        return new F1SessionPacket(header, weather, trackTemperature, airTemperature,
            totalLaps, trackLength, sessionType, trackId, formula)
        {
            SessionTimeLeftSeconds = sessionTimeLeft,
            SessionDurationSeconds = sessionDuration,
            MarshalFlag = marshalFlag,
            SafetyCarStatus = safetyCarStatus
        };
    }

    // Participants layouts: 2023 = 58 B/car (name[48], no tech level, no
    // colours), 2024 = 60 B/car (name[48] + techLevel), 2025 = 57 B/car
    // (name[32] + colours), 2026 = 60 B/car (driver/network/team ids became
    // uint16, name[32] + colours, 24 cars).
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
            if (header.PacketFormat == 2026)
            {
                driverId = reader.ReadUInt16();
                networkId = reader.ReadUInt16();
                teamId = reader.ReadUInt16();
            }
            else
            {
                driverId = reader.ReadByte();
                networkId = reader.ReadByte();
                teamId = reader.ReadByte();
            }

            _ = reader.ReadByte(); // My team flag
            var raceNumber = reader.ReadByte();
            var nationality = reader.ReadByte();
            var name = ReadFixedString(reader, header.PacketFormat >= 2025 ? 32 : 48);
            var yourTelemetry = reader.ReadByte();
            var showOnlineNames = reader.ReadByte();
            var techLevel = header.PacketFormat >= 2024 ? reader.ReadUInt16() : (ushort)0;
            var platform = reader.ReadByte();
            byte numberOfColours = 0;
            var colours = new List<F1Color>(4);
            if (header.PacketFormat >= 2025)
            {
                numberOfColours = reader.ReadByte();
                if (numberOfColours > 4)
                    throw new InvalidDataException("Participant reports more than four livery colours.");
                for (var colourIndex = 0; colourIndex < 4; colourIndex++)
                    colours.Add(new F1Color(reader.ReadByte(), reader.ReadByte(), reader.ReadByte()));
            }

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
            cars.Add(ReadCarLapData(reader, index, header.PacketFormat));

        _ = reader.ReadByte(); // Time trial personal-best car index
        _ = reader.ReadByte(); // Time trial rival car index
        return new F1LapDataPacket(header, cars);
    }

    // LapData is 57 B/car from 2024 on. Format 2023 is 50 B/car: the deltas
    // are plain uint16 milliseconds with no minutes part (so they wrap past
    // 65.535 s) and there are no speed-trap fields, which shifts every field
    // from lapDistance on by two bytes.
    private static F1LapData ReadCarLapData(BinaryReader reader, byte index, ushort packetFormat)
    {
        var legacy = packetFormat == 2023;
        var lastLap = reader.ReadUInt32();
        var currentLapTime = reader.ReadUInt32();
        var sector1 = CombineSector(reader.ReadUInt16(), reader.ReadByte());
        var sector2 = CombineSector(reader.ReadUInt16(), reader.ReadByte());
        int? deltaAhead;
        int? deltaLeader;
        if (legacy)
        {
            deltaAhead = CombineLegacyDelta(reader.ReadUInt16());
            deltaLeader = CombineLegacyDelta(reader.ReadUInt16());
        }
        else
        {
            var deltaAheadMs = reader.ReadUInt16();
            var deltaAheadMinutes = reader.ReadByte();
            var deltaLeaderMs = reader.ReadUInt16();
            var deltaLeaderMinutes = reader.ReadByte();
            deltaAhead = CombineDelta(deltaAheadMs, deltaAheadMinutes);
            deltaLeader = CombineDelta(deltaLeaderMs, deltaLeaderMinutes);
        }

        var lapDistance = reader.ReadSingle();
        var totalDistance = reader.ReadSingle();
        _ = reader.ReadSingle(); // Safety car delta
        var position = reader.ReadByte();
        var currentLap = reader.ReadByte();
        var pitStatus = reader.ReadByte();
        var numPitStops = reader.ReadByte(); // Number of pit stops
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
        if (!legacy)
        {
            _ = reader.ReadSingle(); // Fastest speed trap
            _ = reader.ReadByte(); // Lap of fastest speed trap
        }

        return new F1LapData(
            index,
            lastLap,
            currentLapTime,
            lapDistance,
            totalDistance,
            deltaAhead,
            deltaLeader,
            position,
            currentLap,
            pitStatus,
            sector,
            lapInvalid,
            gridPosition,
            driverStatus,
            resultStatus)
        {
            Sector1Milliseconds = sector1,
            Sector2Milliseconds = sector2,
            NumPitStops = numPitStops
        };
    }

    // Sector times are a minutes part plus a milliseconds part in LapData
    // and Session History in every format 2023-2026. 0 means "not set yet"
    // and 65535/255 is the no-data sentinel; both become null.
    private static int? CombineSector(ushort millisecondsPart, byte minutesPart)
    {
        if (millisecondsPart == ushort.MaxValue || minutesPart == byte.MaxValue)
            return null;
        var total = (minutesPart * 60_000) + millisecondsPart;
        return total > 0 ? total : null;
    }

    private static int? CombineDelta(ushort milliseconds, byte minutes)
    {
        // The game sends 65535/255 when there is no delta to report (for
        // example before the race timing exists); that is "no data", not a
        // 65-second gap, so it becomes null and the UI shows an em dash.
        if (milliseconds == ushort.MaxValue || minutes == byte.MaxValue)
            return null;
        var total = (minutes * 60_000) + milliseconds;
        // A delta beyond ten minutes is not a delta: in practice sessions
        // the game fills these fields with garbage minutes parts (seen
        // live as +15163 s), which must read as "no data", not a gap.
        return total <= 600_000 ? total : null;
    }

    private static int? CombineLegacyDelta(ushort milliseconds) =>
        milliseconds == ushort.MaxValue ? null : milliseconds;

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
