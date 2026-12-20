using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using TReS.Domain;

namespace TReS.Adapters.LMU;

public sealed record LmuSessionInfo(
    string TrackName,
    int VehicleCount,
    double TrackLengthMeters,
    double CurrentElapsedSeconds,
    double EndElapsedSeconds,
    int Session,
    int GamePhase);

public sealed record LmuScoringVehicle(
    int Id,
    string DriverName,
    string VehicleName,
    string VehicleClass,
    int Place,
    int TotalLaps,
    double? BestLapSeconds,
    double? LastLapSeconds,
    double? TimeBehindLeaderSeconds,
    int? LapsBehindLeader,
    double? LapDistanceMeters,
    double? WorldX,
    double? WorldY,
    double? WorldZ);

public sealed record LmuScoringChunk(
    int ScoringSequence,
    int ChunkIndex,
    IReadOnlyList<LmuScoringVehicle> Vehicles);

public sealed record LmuScoringAssembly(
    int ScoringSequence,
    int ExpectedVehicles,
    IReadOnlyList<LmuScoringVehicle> Vehicles)
{
    public bool IsComplete => ExpectedVehicles > 0 && Vehicles.Count >= ExpectedVehicles;
}

/// <summary>Parses LMU-Socket JSON datagrams. No sockets or simulator process access are required.</summary>
public static class LmuJsonPacketParser
{
    public static bool TryGetPacketType(ReadOnlyMemory<byte> utf8Json, out string packetType)
    {
        packetType = string.Empty;
        try
        {
            using var document = JsonDocument.Parse(utf8Json);
            // TryGetProperty throws on non-object roots; a datagram like "[]" must be
            // rejected as a bad packet, not kill the adapter receive loop.
            return document.RootElement.ValueKind == JsonValueKind.Object &&
                TryGetString(document.RootElement, "Type", out packetType);
        }
        catch (JsonException)
        {
            return false;
        }
    }

    public static bool TryParseSessionInfo(ReadOnlyMemory<byte> utf8Json, out LmuSessionInfo? session)
    {
        session = null;
        try
        {
            using var document = JsonDocument.Parse(utf8Json);
            var root = document.RootElement;
            if (!HasType(root, "ScoringInfoV01") ||
                !TryGetString(root, "mTrackName", out var trackName) ||
                !TryGetInt32(root, "mNumVehicles", out var vehicleCount) ||
                !TryGetDouble(root, "mLapDist", out var trackLength) ||
                !TryGetDouble(root, "mCurrentET", out var currentElapsed) ||
                !TryGetDouble(root, "mEndET", out var endElapsed) ||
                !TryGetInt32(root, "mSession", out var sessionType) ||
                !TryGetInt32(root, "mGamePhase", out var gamePhase))
                return false;

            if (vehicleCount < 0 || !double.IsFinite(trackLength) || trackLength < 0 ||
                !double.IsFinite(currentElapsed) || !double.IsFinite(endElapsed))
                return false;

            session = new LmuSessionInfo(trackName, vehicleCount, trackLength,
                currentElapsed, endElapsed, sessionType, gamePhase);
            return true;
        }
        catch (JsonException)
        {
            return false;
        }
    }

    public static bool TryParseScoringChunk(ReadOnlyMemory<byte> utf8Json, out LmuScoringChunk? chunk)
    {
        chunk = null;
        try
        {
            using var document = JsonDocument.Parse(utf8Json);
            var root = document.RootElement;
            if (!HasType(root, "ScoringVehicles") ||
                !TryGetInt32(root, "mScoringSeq", out var sequence) ||
                !TryGetInt32(root, "mChunk", out var chunkIndex) ||
                !root.TryGetProperty("mVehicles", out var vehiclesElement) ||
                vehiclesElement.ValueKind != JsonValueKind.Array)
                return false;

            var vehicles = new List<LmuScoringVehicle>();
            foreach (var item in vehiclesElement.EnumerateArray())
            {
                if (!TryParseVehicle(item, out var vehicle))
                    return false;
                vehicles.Add(vehicle!);
            }

            chunk = new LmuScoringChunk(sequence, chunkIndex, vehicles);
            return true;
        }
        catch (JsonException)
        {
            return false;
        }
    }

    private static bool TryParseVehicle(JsonElement item, out LmuScoringVehicle? vehicle)
    {
        vehicle = null;
        if (item.ValueKind != JsonValueKind.Object ||
            !TryGetInt32(item, "mID", out var id) ||
            !TryGetString(item, "mDriverName", out var driverName) ||
            !TryGetString(item, "mVehicleName", out var vehicleName) ||
            !TryGetString(item, "mVehicleClass", out var vehicleClass) ||
            !TryGetInt32(item, "mPlace", out var place) ||
            !TryGetInt32(item, "mTotalLaps", out var totalLaps))
            return false;

        var position = item.TryGetProperty("mPos", out var pos) && pos.ValueKind == JsonValueKind.Object;
        var x = position && TryGetDouble(pos, "x", out var px) ? px : (double?)null;
        var y = position && TryGetDouble(pos, "y", out var py) ? py : (double?)null;
        var z = position && TryGetDouble(pos, "z", out var pz) ? pz : (double?)null;

        vehicle = new LmuScoringVehicle(
            id, driverName, vehicleName, vehicleClass, place, totalLaps,
            GetOptionalDouble(item, "mBestLapTime"),
            GetOptionalDouble(item, "mLastLapTime"),
            GetOptionalDouble(item, "mTimeBehindLeader"),
            GetOptionalInt32(item, "mLapsBehindLeader"),
            GetOptionalDouble(item, "mLapDist"),
            x, y, z);
        return true;
    }

    private static bool HasType(JsonElement root, string expected) =>
        root.ValueKind == JsonValueKind.Object &&
        TryGetString(root, "Type", out var actual) &&
        string.Equals(actual, expected, StringComparison.Ordinal);

    private static bool TryGetString(JsonElement element, string name, out string value)
    {
        value = string.Empty;
        if (!element.TryGetProperty(name, out var property) || property.ValueKind != JsonValueKind.String)
            return false;
        value = property.GetString() ?? string.Empty;
        return true;
    }

    private static bool TryGetInt32(JsonElement element, string name, out int value)
    {
        value = 0;
        return element.TryGetProperty(name, out var property) &&
               property.ValueKind == JsonValueKind.Number &&
               property.TryGetInt32(out value);
    }

    private static bool TryGetDouble(JsonElement element, string name, out double value)
    {
        value = 0;
        return element.TryGetProperty(name, out var property) &&
               property.ValueKind == JsonValueKind.Number &&
               property.TryGetDouble(out value) &&
               double.IsFinite(value);
    }

    private static double? GetOptionalDouble(JsonElement element, string name) =>
        TryGetDouble(element, name, out var value) ? value : null;

    private static int? GetOptionalInt32(JsonElement element, string name) =>
        TryGetInt32(element, name, out var value) ? value : null;
}

/// <summary>Combines chunked ScoringVehicles packets and only marks a grid complete when all expected IDs arrived.</summary>
public sealed class LmuScoringChunkAssembler
{
    private readonly Dictionary<int, LmuScoringVehicle> _vehicles = new();
    private int? _activeSequence;
    private int _expectedVehicles;

    public void SetExpectedVehicleCount(int expectedVehicles)
    {
        if (expectedVehicles < 0)
            throw new ArgumentOutOfRangeException(nameof(expectedVehicles));

        if (_expectedVehicles != expectedVehicles)
        {
            Reset();
            _expectedVehicles = expectedVehicles;
        }
    }

    public void Reset()
    {
        _vehicles.Clear();
        _activeSequence = null;
    }

    public void BeginSequence(int scoringSequence, int expectedVehicles)
    {
        if (expectedVehicles < 0)
            throw new ArgumentOutOfRangeException(nameof(expectedVehicles));

        if (_activeSequence != scoringSequence || _expectedVehicles != expectedVehicles)
        {
            _vehicles.Clear();
            _activeSequence = scoringSequence;
            _expectedVehicles = expectedVehicles;
        }
    }

    public LmuScoringAssembly Accept(LmuScoringChunk chunk)
    {
        ArgumentNullException.ThrowIfNull(chunk);
        if (_activeSequence != chunk.ScoringSequence)
            BeginSequence(chunk.ScoringSequence, _expectedVehicles);

        foreach (var vehicle in chunk.Vehicles)
            _vehicles[vehicle.Id] = vehicle;

        var ordered = _vehicles.Values
            .OrderBy(v => v.Place <= 0 ? int.MaxValue : v.Place)
            .ThenBy(v => v.Id)
            .ToArray();

        return new LmuScoringAssembly(chunk.ScoringSequence, _expectedVehicles, ordered);
    }
}

/// <summary>Maps a complete LMU scoring grid into the shared domain. LMU does not expose a manufacturer field here.</summary>
public static class LmuSnapshotMapper
{
    public static bool TryCreateSnapshot(
        LmuSessionInfo session,
        LmuScoringAssembly assembly,
        DateTimeOffset receivedAt,
        out SessionSnapshot? snapshot)
    {
        ArgumentNullException.ThrowIfNull(session);
        ArgumentNullException.ThrowIfNull(assembly);
        snapshot = null;

        if (!assembly.IsComplete || assembly.Vehicles.Count != session.VehicleCount)
            return false;

        var cars = assembly.Vehicles.Select(vehicle =>
        {
            var driverId = string.IsNullOrWhiteSpace(vehicle.DriverName)
                ? $"lmu-driver-{vehicle.Id}"
                : vehicle.DriverName.Trim();

            var hasWorldPosition = vehicle.WorldX.HasValue && vehicle.WorldY.HasValue && vehicle.WorldZ.HasValue;
            TelemetryPosition? position = hasWorldPosition
                ? new TelemetryPosition(PositionKind.World3D, vehicle.WorldX, vehicle.WorldY, vehicle.WorldZ,
                    null, DistanceUnit.Meter, "LMU-world")
                : null;

            double? lapProgress = null;
            if (session.TrackLengthMeters > 0 &&
                vehicle.LapDistanceMeters is double lapDistance &&
                double.IsFinite(lapDistance) && lapDistance >= 0)
            {
                var progress = lapDistance / session.TrackLengthMeters;
                if (double.IsFinite(progress) && progress is >= 0 and <= 1)
                    lapProgress = progress;
            }

            if (position is null && lapProgress is double validProgress)
                position = new TelemetryPosition(PositionKind.TrackProgress, null, null, null,
                    validProgress, null, "LMU-track-progress");

            var stableDriverId = string.IsNullOrWhiteSpace(vehicle.DriverName)
                ? $"lmu-driver-unknown:{vehicle.Id}"
                : $"lmu-driver:{vehicle.DriverName.Trim().ToUpperInvariant()}";

            GapMeasurement? gap = null;
            if (vehicle.TimeBehindLeaderSeconds is double seconds &&
                double.IsFinite(seconds) && seconds >= 0)
                gap = new GapMeasurement(seconds, GapKind.TimeToLeader, GapUnit.Seconds);
            else if (vehicle.LapsBehindLeader is int laps && laps > 0)
                gap = new GapMeasurement(laps, GapKind.LapsToLeader, GapUnit.Laps);

            return new CarTelemetry(
                new DriverIdentity(stableDriverId, driverId, vehicle.VehicleName,
                    null, null, vehicle.VehicleClass),
                vehicle.Place > 0 ? vehicle.Place : null,
                null,
                vehicle.TotalLaps >= 0 ? vehicle.TotalLaps : null,
                ToLapTime(vehicle.LastLapSeconds),
                ToLapTime(vehicle.BestLapSeconds),
                ToLapTime(vehicle.TimeBehindLeaderSeconds),
                hasWorldPosition ? vehicle.WorldX : null,
                hasWorldPosition ? vehicle.WorldY : null,
                hasWorldPosition ? vehicle.WorldZ : null,
                null)
            {
                ParticipantId = $"lmu-entry:{vehicle.Id}",
                Position = position,
                Gap = gap,
                LeaderGap = gap,
                WorldPosition = hasWorldPosition ? position : null,
                LapProgress = lapProgress
            };
        }).ToArray();

        // LMU exposes time/laps behind the leader natively; the interval to
        // the car ahead is derived from leader gaps where that is sound.
        snapshot = new SessionSnapshot("lmu", session.TrackName, null, receivedAt,
            GapDerivation.DeriveIntervals(cars))
        {
            TrackId = string.IsNullOrWhiteSpace(session.TrackName) ? null : session.TrackName.Trim(),
            Phase = SessionPhase.Unknown
        };
        return true;
    }

    private static TimeSpan? ToLapTime(double? seconds) =>
        seconds is > 0 && double.IsFinite(seconds.Value)
            ? TimeSpan.FromSeconds(seconds.Value)
            : null;
}
