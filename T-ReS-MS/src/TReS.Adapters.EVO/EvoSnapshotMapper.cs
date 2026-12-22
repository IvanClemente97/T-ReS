using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Buffers.Binary;
using TReS.Domain;

namespace TReS.Adapters.EVO;

/// <summary>
/// Maps the documented AC EVO graphics/static shared-memory pages.
/// car_ids is a community-documented 2026 extension and must be confirmed against the installed game build.
/// </summary>
public static class EvoSnapshotMapper
{
    public const int GraphicsMinimumSize = 4900;
    public const int StaticMinimumSize = 208;
    public const int MaximumCars = 60;

    private const int PlayerIdLowOffset = 24;
    private const int PlayerIdHighOffset = 32;
    private const int TotalLapsOffset = 2384;
    private const int CurrentPositionOffset = 2388;
    private const int TotalDriversOffset = 2392;
    private const int LastLapOffset = 2396;
    private const int BestLapOffset = 2400;
    private const int DriverNameOffset = 3020;
    private const int DriverSurnameOffset = 3053;
    private const int CarModelOffset = 3086;
    private const int CoordinatesOffset = 3124;
    private const int GapAheadOffset = 3844;
    private const int GapBehindOffset = 3848;
    private const int ActiveCarsOffset = 3852;
    private const int CarIdsOffset = 3940;

    public static bool TryCreateSnapshot(
        ReadOnlySpan<byte> graphics,
        ReadOnlySpan<byte> staticPage,
        DateTimeOffset sourceTimestamp,
        out SessionSnapshot? snapshot) =>
        TryCreateSnapshot(graphics, staticPage, ReadOnlySpan<byte>.Empty, sourceTimestamp, out snapshot);

    public static bool TryCreateSnapshot(
        ReadOnlySpan<byte> graphics,
        ReadOnlySpan<byte> staticPage,
        ReadOnlySpan<byte> physics,
        DateTimeOffset sourceTimestamp,
        out SessionSnapshot? snapshot)
    {
        snapshot = null;
        if (graphics.Length < GraphicsMinimumSize || staticPage.Length < StaticMinimumSize)
            return false;

        var activeCars = graphics[ActiveCarsOffset];
        if (activeCars is 0 or > MaximumCars)
            return false;

        // Early Access layout gate: refuse an unknown shared-memory major
        // version instead of interpreting shifted fields as telemetry.
        var smVersion = ReadAscii(staticPage, 0, 15);
        if (!string.IsNullOrWhiteSpace(smVersion) &&
            !smVersion.StartsWith("1.", StringComparison.Ordinal) &&
            !smVersion.StartsWith("0.", StringComparison.Ordinal))
            return false;

        var playerLow = ReadUInt64(graphics, PlayerIdLowOffset);
        var playerHigh = ReadUInt64(graphics, PlayerIdHighOffset);
        var playerName = JoinName(
            ReadAscii(graphics, DriverNameOffset, 33),
            ReadAscii(graphics, DriverSurnameOffset, 33));
        var playerCarModel = ReadAscii(graphics, CarModelOffset, 33);

        var playerLaps = ReadInt32(graphics, TotalLapsOffset);
        var playerPosition = ReadUInt32(graphics, CurrentPositionOffset);
        _ = ReadUInt32(graphics, TotalDriversOffset);
        var playerLastLap = ReadInt32(graphics, LastLapOffset);
        var playerBestLap = ReadInt32(graphics, BestLapOffset);
        var gapAhead = ReadSingle(graphics, GapAheadOffset);
        _ = ReadSingle(graphics, GapBehindOffset);

        var cars = new List<CarTelemetry>(activeCars);
        for (var index = 0; index < activeCars; index++)
        {
            var idOffset = CarIdsOffset + (index * 16);
            var low = ReadUInt64(graphics, idOffset);
            var high = ReadUInt64(graphics, idOffset + 8);
            var hasGuid = low != 0 || high != 0;
            var isPlayer = hasGuid && low == playerLow && high == playerHigh;
            var guid = hasGuid ? $"{high:X16}{low:X16}" : null;
            var participantId = guid is null ? $"evo-slot:{index}" : $"evo:{guid}";
            var driverId = guid is null ? $"evo-slot:{index}" : $"evo-driver:{guid}";

            var coordinateOffset = CoordinatesOffset + (index * 12);
            var x = ReadSingle(graphics, coordinateOffset);
            var y = ReadSingle(graphics, coordinateOffset + 4);
            var z = ReadSingle(graphics, coordinateOffset + 8);
            TelemetryPosition? position = float.IsFinite(x) && float.IsFinite(y) && float.IsFinite(z) &&
                Math.Abs(x) <= 100000 && Math.Abs(y) <= 100000 && Math.Abs(z) <= 100000
                ? new TelemetryPosition(PositionKind.World3D, x, y, z, null,
                    DistanceUnit.Meter, "AC-EVO-world-XYZ")
                : null;

            var displayName = isPlayer
                ? (string.IsNullOrWhiteSpace(playerName) ? "Player" : playerName)
                : guid is null
                    ? $"EVO slot {index + 1}"
                    : $"EVO entry {index + 1}";

            var driver = new DriverIdentity(
                driverId,
                displayName,
                isPlayer ? NullIfEmpty(playerCarModel) : null,
                null,
                null,
                null);

            var gap = isPlayer && float.IsFinite(gapAhead) && gapAhead > 0
                ? new GapMeasurement(gapAhead, GapKind.TimeToCarAhead, GapUnit.Seconds)
                : null;

            cars.Add(new CarTelemetry(
                driver,
                isPlayer && playerPosition is > 0 and <= MaximumCars ? (int)playerPosition : null,
                null,
                isPlayer && playerLaps >= 0 ? playerLaps : null,
                isPlayer ? ToLapTime(playerLastLap) : null,
                isPlayer ? ToLapTime(playerBestLap) : null,
                null,
                null,
                null,
                null,
                null)
            {
                ParticipantId = participantId,
                IsPlayer = isPlayer,
                Position = position,
                Gap = gap,
                IntervalGap = gap,
                WorldPosition = position,
                SpeedKmh = isPlayer ? PhysicsSpeed(physics) : null,
                Throttle = isPlayer ? PhysicsUnit(physics, 4) : null,
                Brake = isPlayer ? PhysicsUnit(physics, 8) : null,
                Gear = isPlayer ? PhysicsGear(physics) : null,
                FuelLiters = isPlayer ? PhysicsFinite(physics, 12, 0, 1000) : null,
                Steering = isPlayer ? PhysicsFinite(physics, 24, -10, 10) : null,
                TyrePressuresBar = isPlayer ? PhysicsWheels(physics, 88, v => v * 0.0689476, 0.5, 5) : null,
                TyreInnerTempsC = isPlayer ? PhysicsWheels(physics, 152, v => v, -50, 300) : null,
                BrakeTempsC = isPlayer ? PhysicsWheels(physics, 348, v => v, -50, 1500) : null
            });
        }

        var trackName = ReadAscii(staticPage, 136, 33);
        var trackLayout = ReadAscii(staticPage, 169, 33);
        var trackId = string.IsNullOrWhiteSpace(trackName)
            ? null
            : string.IsNullOrWhiteSpace(trackLayout) ? trackName : $"{trackName}:{trackLayout}";
        var eventId = staticPage[69];
        var sessionId = staticPage[70];

        snapshot = new SessionSnapshot(
            "assetto_corsa_evo",
            NullIfEmpty(trackName),
            NullIfEmpty(trackLayout),
            sourceTimestamp,
            cars)
        {
            TrackId = trackId,
            SessionId = $"{eventId}:{sessionId}",
            Phase = PhaseFromStatic(staticPage),
            TrackLengthMeters = staticPage.Length >= 208 &&
                                float.IsFinite(ReadSingle(staticPage, 204)) &&
                                ReadSingle(staticPage, 204) is > 1 and <= 100000
                ? ReadSingle(staticPage, 204) : null
        };

        var issues = TelemetrySnapshotValidator.Validate(snapshot, sourceTimestamp, TimeSpan.FromSeconds(1));
        if (issues.Count > 0)
        {
            snapshot = null;
            return false;
        }

        return true;
    }

    private static SessionPhase PhaseFromStatic(ReadOnlySpan<byte> staticPage)
    {
        var session = ReadAscii(staticPage, 36, 33).ToLowerInvariant();
        if (session.Contains("race") || session.Contains("carrera")) return SessionPhase.Race;
        if (session.Contains("qual") || session.Contains("clasif")) return SessionPhase.Qualifying;
        if (session.Contains("practice") || session.Contains("entren")) return SessionPhase.Practice;
        if (session.Contains("hotlap")) return SessionPhase.Hotlap;
        if (session.Contains("time") && session.Contains("attack")) return SessionPhase.TimeAttack;
        return SessionPhase.Unknown;
    }

    private static double? PhysicsFinite(ReadOnlySpan<byte> physics, int offset, double min, double max)
    {
        if (physics.Length < offset + 4) return null;
        var value = ReadSingle(physics, offset);
        return float.IsFinite(value) && value >= min && value <= max ? value : null;
    }

    private static double? PhysicsUnit(ReadOnlySpan<byte> physics, int offset) =>
        PhysicsFinite(physics, offset, 0, 1);

    private static int? PhysicsSpeed(ReadOnlySpan<byte> physics) =>
        PhysicsFinite(physics, 28, 0, 500) is double kmh ? (int)Math.Round(kmh) : null;

    private static int? PhysicsGear(ReadOnlySpan<byte> physics)
    {
        if (physics.Length < 20) return null;
        var gear = ReadInt32(physics, 16);
        return gear is >= 0 and <= 10 ? gear - 1 : null;
    }

    private static IReadOnlyList<double>? PhysicsWheels(
        ReadOnlySpan<byte> physics, int offset, Func<double, double> convert, double min, double max)
    {
        if (physics.Length < offset + 16) return null;
        var values = new double[4];
        for (var i = 0; i < 4; i++)
        {
            var value = convert(ReadSingle(physics, offset + i * 4));
            if (!double.IsFinite(value) || value < min || value > max) return null;
            values[i] = value;
        }
        return values;
    }

    private static TimeSpan? ToLapTime(int milliseconds) =>
        milliseconds is > 0 and <= 600000 ? TimeSpan.FromMilliseconds(milliseconds) : null;

    private static string ReadAscii(ReadOnlySpan<byte> buffer, int offset, int length)
    {
        var slice = buffer.Slice(offset, length);
        var terminator = slice.IndexOf((byte)0);
        if (terminator >= 0)
            slice = slice[..terminator];
        return Encoding.ASCII.GetString(slice).Trim();
    }

    private static string JoinName(string first, string last) =>
        string.Join(" ", new[] { first, last }.Where(value => !string.IsNullOrWhiteSpace(value)));

    private static string? NullIfEmpty(string value) =>
        string.IsNullOrWhiteSpace(value) ? null : value;

    private static int ReadInt32(ReadOnlySpan<byte> buffer, int offset) =>
        BinaryPrimitives.ReadInt32LittleEndian(buffer.Slice(offset, 4));

    private static uint ReadUInt32(ReadOnlySpan<byte> buffer, int offset) =>
        BinaryPrimitives.ReadUInt32LittleEndian(buffer.Slice(offset, 4));

    private static ulong ReadUInt64(ReadOnlySpan<byte> buffer, int offset) =>
        BinaryPrimitives.ReadUInt64LittleEndian(buffer.Slice(offset, 8));

    private static float ReadSingle(ReadOnlySpan<byte> buffer, int offset) =>
        BitConverter.Int32BitsToSingle(ReadInt32(buffer, offset));
}
