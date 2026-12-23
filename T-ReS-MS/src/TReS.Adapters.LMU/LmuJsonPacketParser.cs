using System;
using System.Collections.Generic;
using System.Globalization;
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
    double? WorldZ,
    bool IsPlayer = false,
    double? TimeBehindNextSeconds = null,
    int? PitStops = null,
    bool? InPits = null,
    int? CurrentSector = null,
    double? BestSector1Seconds = null,
    double? BestSector2Seconds = null,
    double? LastSector1Seconds = null,
    double? LastSector2Seconds = null);

/// <summary>Player/all-car physics channels from TelemInfoV01 (throttle,
/// brake, gear…), keyed by the same mID as scoring. Without these the lap
/// analysis trace for LMU-Socket sessions has no pedals/gear at all.</summary>
public sealed record LmuTelemetryVehicle(
    int Id,
    int? Gear,
    double? Throttle,
    double? Brake,
    double? Steering,
    double? FuelLiters,
    double? SpeedKmh,
    bool? DrsActive);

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
                TryGetStringAny(document.RootElement, out packetType, "Type", "type", "PacketType");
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
            if (!HasType(root, "ScoringInfoV01"))
                return false;
            // Tolerant: plugin versions omit/rename optional fields; only a
            // vehicle count is essential to know when a grid is complete.
            TryGetStringAny(root, out var trackName, "mTrackName", "trackName", "TrackName");
            if (!TryGetInt32Any(root, out var vehicleCount, "mNumVehicles", "numVehicles", "NumVehicles"))
                return false;
            TryGetDoubleAny(root, out var trackLength, "mLapDist", "lapDist", "TrackLength");
            TryGetDoubleAny(root, out var currentElapsed, "mCurrentET", "currentET");
            TryGetDoubleAny(root, out var endElapsed, "mEndET", "endET");
            TryGetInt32Any(root, out var sessionType, "mSession", "session");
            TryGetInt32Any(root, out var gamePhase, "mGamePhase", "gamePhase");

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
            if (!HasType(root, "ScoringVehicles"))
                return false;
            TryGetInt32Any(root, out var sequence, "mScoringSeq", "scoringSeq", "seq");
            TryGetInt32Any(root, out var chunkIndex, "mChunk", "chunk", "chunkIndex");
            if (!TryGetArrayAny(root, out var vehiclesElement, "mVehicles", "vehicles", "Vehicles"))
                return false;

            var vehicles = new List<LmuScoringVehicle>();
            foreach (var item in vehiclesElement.EnumerateArray())
            {
                // One malformed vehicle must not reject the whole chunk.
                if (TryParseVehicle(item, out var vehicle) && vehicle is not null)
                    vehicles.Add(vehicle);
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
            !TryGetInt32Any(item, out var id, "mID", "id", "Id"))
            return false;
        TryGetStringAny(item, out var driverName, "mDriverName", "driverName", "DriverName");
        TryGetStringAny(item, out var vehicleName, "mVehicleName", "vehicleName", "VehicleName");
        TryGetStringAny(item, out var vehicleClass, "mVehicleClass", "vehicleClass", "VehicleClass");
        TryGetInt32Any(item, out var place, "mPlace", "place", "Place");
        TryGetInt32Any(item, out var totalLaps, "mTotalLaps", "totalLaps", "TotalLaps");

        double? x = null, y = null, z = null;
        if (item.TryGetProperty("mPos", out var pos) || item.TryGetProperty("pos", out pos))
        {
            if (pos.ValueKind == JsonValueKind.Object)
            {
                if (TryGetDoubleAny(pos, out var px, "x", "X")) x = px;
                if (TryGetDoubleAny(pos, out var py, "y", "Y")) y = py;
                if (TryGetDoubleAny(pos, out var pz, "z", "Z")) z = pz;
            }
            else if (pos.ValueKind == JsonValueKind.Array && pos.GetArrayLength() >= 3)
            {
                x = NumberOrNull(pos[0]); y = NumberOrNull(pos[1]); z = NumberOrNull(pos[2]);
            }
        }

        vehicle = new LmuScoringVehicle(
            id, driverName, vehicleName, vehicleClass, place, totalLaps,
            GetOptionalDouble(item, "mBestLapTime"),
            GetOptionalDouble(item, "mLastLapTime"),
            GetOptionalDouble(item, "mTimeBehindLeader"),
            GetOptionalInt32(item, "mLapsBehindLeader"),
            GetOptionalDouble(item, "mLapDist"),
            x, y, z,
            IsPlayer: GetOptionalBool(item, "mIsPlayer") ?? GetOptionalBool(item, "isPlayer") ?? false,
            TimeBehindNextSeconds: GetOptionalDouble(item, "mTimeBehindNext"),
            PitStops: GetOptionalInt32(item, "mNumPitstops") ?? GetOptionalInt32(item, "mNumPitStops"),
            InPits: GetOptionalBool(item, "mInPits"),
            // ISI mSector: 0 = sector 3, 1 = sector 1, 2 = sector 2.
            CurrentSector: GetOptionalInt32(item, "mSector") switch
            {
                0 => 3, 1 => 1, 2 => 2, _ => null
            },
            BestSector1Seconds: GetOptionalDouble(item, "mBestSector1"),
            BestSector2Seconds: GetOptionalDouble(item, "mBestSector2"),
            LastSector1Seconds: GetOptionalDouble(item, "mLastSector1"),
            LastSector2Seconds: GetOptionalDouble(item, "mLastSector2"));
        return true;
    }

    /// <summary>Parse a TelemInfoV01 datagram. The plugin sends either one
    /// vehicle object or an array under mVehicles/vehicles depending on the
    /// telemetry mode; both shapes are accepted, field names are the ISI
    /// struct names. Unknown/absent channels stay null, never invented.</summary>
    public static bool TryParseTelemetry(
        ReadOnlyMemory<byte> utf8Json, out IReadOnlyList<LmuTelemetryVehicle> vehicles)
    {
        vehicles = Array.Empty<LmuTelemetryVehicle>();
        try
        {
            using var document = JsonDocument.Parse(utf8Json);
            var root = document.RootElement;
            if (!HasType(root, "TelemInfoV01"))
                return false;
            var list = new List<LmuTelemetryVehicle>();
            if (TryGetArrayAny(root, out var array, "mVehicles", "vehicles", "Vehicles", "mTelemInfo"))
            {
                foreach (var item in array.EnumerateArray())
                    if (TryParseTelemetryVehicle(item, out var vehicle) && vehicle is not null)
                        list.Add(vehicle);
            }
            else if (TryParseTelemetryVehicle(root, out var single) && single is not null)
            {
                list.Add(single);
            }
            vehicles = list;
            return list.Count > 0;
        }
        catch (JsonException)
        {
            return false;
        }
    }

    private static bool TryParseTelemetryVehicle(JsonElement item, out LmuTelemetryVehicle? vehicle)
    {
        vehicle = null;
        if (item.ValueKind != JsonValueKind.Object ||
            !TryGetInt32Any(item, out var id, "mID", "id", "Id"))
            return false;
        double? Channel(params string[] names)
        {
            foreach (var name in names)
                if (GetOptionalDouble(item, name) is double value && value is >= -1 and <= 1)
                    return Math.Clamp(value, -1, 1);
            return null;
        }
        double? speed = null;
        if (item.TryGetProperty("mLocalVel", out var vel) || item.TryGetProperty("localVel", out vel))
        {
            double? vx = null, vy = null, vz = null;
            if (vel.ValueKind == JsonValueKind.Object)
            {
                vx = GetOptionalDouble(vel, "x") ?? GetOptionalDouble(vel, "X");
                vy = GetOptionalDouble(vel, "y") ?? GetOptionalDouble(vel, "Y");
                vz = GetOptionalDouble(vel, "z") ?? GetOptionalDouble(vel, "Z");
            }
            else if (vel.ValueKind == JsonValueKind.Array && vel.GetArrayLength() >= 3)
            {
                vx = NumberOrNull(vel[0]); vy = NumberOrNull(vel[1]); vz = NumberOrNull(vel[2]);
            }
            if (vx is double x && vy is double y && vz is double z)
            {
                var kmh = Math.Sqrt(x * x + y * y + z * z) * 3.6;
                if (kmh is >= 0 and <= 500) speed = kmh;
            }
        }
        vehicle = new LmuTelemetryVehicle(
            id,
            GetOptionalInt32(item, "mGear") is int gear && gear is >= -1 and <= 10 ? gear : null,
            Channel("mUnfilteredThrottle", "mFilteredThrottle", "throttle"),
            Channel("mUnfilteredBrake", "mFilteredBrake", "brake"),
            Channel("mUnfilteredSteering", "mFilteredSteering", "steering"),
            GetOptionalDouble(item, "mFuel") is double fuel && fuel is >= 0 and <= 1000 ? fuel : null,
            speed,
            GetOptionalBool(item, "mDrsActive") ?? GetOptionalBool(item, "mDRSActive"));
        return true;
    }

    private static bool HasType(JsonElement root, string expected) =>
        root.ValueKind == JsonValueKind.Object &&
        TryGetStringAny(root, out var actual, "Type", "type", "PacketType") &&
        string.Equals(actual, expected, StringComparison.OrdinalIgnoreCase);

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
        if (!element.TryGetProperty(name, out var property))
            return false;
        if (property.ValueKind == JsonValueKind.Number)
        {
            if (property.TryGetInt32(out value))
                return true;
            if (property.TryGetDouble(out var d) && double.IsFinite(d))
            { value = (int)Math.Round(d); return true; }
            return false;
        }
        return property.ValueKind == JsonValueKind.String &&
               int.TryParse(property.GetString(), NumberStyles.Integer,
                   CultureInfo.InvariantCulture, out value);
    }

    private static bool TryGetStringAny(JsonElement e, out string v, params string[] names)
    { foreach (var n in names) if (TryGetString(e, n, out v)) return true; v = string.Empty; return false; }
    private static bool TryGetInt32Any(JsonElement e, out int v, params string[] names)
    { foreach (var n in names) if (TryGetInt32(e, n, out v)) return true; v = 0; return false; }
    private static bool TryGetDoubleAny(JsonElement e, out double v, params string[] names)
    { foreach (var n in names) if (TryGetDouble(e, n, out v)) return true; v = 0; return false; }
    private static bool TryGetArrayAny(JsonElement e, out JsonElement v, params string[] names)
    {
        foreach (var n in names)
            if (e.TryGetProperty(n, out v) && v.ValueKind == JsonValueKind.Array) return true;
        v = default; return false;
    }
    private static double? NumberOrNull(JsonElement e) =>
        e.ValueKind == JsonValueKind.Number && e.TryGetDouble(out var d) && double.IsFinite(d) ? d : null;
    private static bool? GetOptionalBool(JsonElement e, string name)
    {
        if (!e.TryGetProperty(name, out var p)) return null;
        return p.ValueKind switch
        {
            JsonValueKind.True => true,
            JsonValueKind.False => false,
            JsonValueKind.Number => p.TryGetDouble(out var d) ? d != 0 : null,
            JsonValueKind.String => bool.TryParse(p.GetString(), out var b) ? b : null,
            _ => null
        };
    }

    private static bool TryGetDouble(JsonElement element, string name, out double value)
    {
        value = 0;
        if (!element.TryGetProperty(name, out var property))
            return false;
        if (property.ValueKind == JsonValueKind.String)
            return double.TryParse(property.GetString(), NumberStyles.Float,
                       CultureInfo.InvariantCulture, out value) && double.IsFinite(value);
        return property.ValueKind == JsonValueKind.Number &&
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
        out SessionSnapshot? snapshot) =>
        TryCreateSnapshot(session, assembly, receivedAt, null, out snapshot);

    public static bool TryCreateSnapshot(
        LmuSessionInfo session,
        LmuScoringAssembly assembly,
        DateTimeOffset receivedAt,
        IReadOnlyDictionary<int, LmuTelemetryVehicle>? telemetryById,
        out SessionSnapshot? snapshot)
    {
        ArgumentNullException.ThrowIfNull(session);
        ArgumentNullException.ThrowIfNull(assembly);
        snapshot = null;

        if (!assembly.IsComplete || assembly.Vehicles.Count < session.VehicleCount)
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
                // Tolerate lapDist a hair past the line instead of dropping
                // progress (and the map/segment) at the start/finish.
                if (double.IsFinite(progress) && progress is >= 0 and <= 1.02)
                    lapProgress = Math.Clamp(progress, 0, 1);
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
                    null, null, string.IsNullOrWhiteSpace(vehicle.VehicleClass)
                        ? null : vehicle.VehicleClass.Trim()),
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
                IsPlayer = vehicle.IsPlayer,
                IntervalGap = vehicle.TimeBehindNextSeconds is double next &&
                              double.IsFinite(next) && next >= 0
                    ? new GapMeasurement(next, GapKind.TimeToCarAhead, GapUnit.Seconds) : null,
                PitStops = vehicle.PitStops,
                CurrentSector = vehicle.CurrentSector,
                // ISI sector2 fields are cumulative (S1+S2): S2 and S3 are
                // differences of the same lap. Best S3 cannot be derived
                // (best fields come from different laps) and stays null;
                // the tower shows last-lap S3, which is real (Fuji included).
                BestSector1Time = ToLapTime(vehicle.BestSector1Seconds),
                BestSector2Time = Difference(vehicle.BestSector2Seconds, vehicle.BestSector1Seconds),
                Sector1Time = ToLapTime(vehicle.LastSector1Seconds),
                Sector2Time = Difference(vehicle.LastSector2Seconds, vehicle.LastSector1Seconds),
                Sector3Time = Difference(vehicle.LastLapSeconds, vehicle.LastSector2Seconds),
                Position = position,
                SpeedKmh = telemetryById is not null &&
                           telemetryById.TryGetValue(vehicle.Id, out var telem) &&
                           telem.SpeedKmh is double kmh
                    ? (int)Math.Round(kmh) : null,
                Throttle = telemetryById is not null &&
                           telemetryById.TryGetValue(vehicle.Id, out var telem2)
                    ? telem2.Throttle : null,
                Brake = telemetryById is not null &&
                        telemetryById.TryGetValue(vehicle.Id, out var telem3)
                    ? telem3.Brake : null,
                Steering = telemetryById is not null &&
                           telemetryById.TryGetValue(vehicle.Id, out var telem4)
                    ? telem4.Steering : null,
                Gear = telemetryById is not null &&
                       telemetryById.TryGetValue(vehicle.Id, out var telem5)
                    ? telem5.Gear : null,
                FuelLiters = telemetryById is not null &&
                             telemetryById.TryGetValue(vehicle.Id, out var telem6)
                    ? telem6.FuelLiters : null,
                DrsActive = telemetryById is not null &&
                            telemetryById.TryGetValue(vehicle.Id, out var telem7)
                    ? telem7.DrsActive : null,
                InPits = vehicle.InPits,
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
            // ISI mSession, same scale as native LMU_Data: 0-4 practice,
            // 5-8 qualifying, 9 warmup, 10-13 race; mGamePhase 8 = finished.
            Phase = session.GamePhase == 8 ? SessionPhase.Finished : session.Session switch
            {
                >= 10 and <= 13 => SessionPhase.Race,
                >= 5 and <= 8 => SessionPhase.Qualifying,
                9 => SessionPhase.Warmup,
                >= 0 and <= 4 => SessionPhase.Practice,
                _ => SessionPhase.Unknown
            },
            SessionTimeRemaining = session.EndElapsedSeconds > session.CurrentElapsedSeconds
                ? TimeSpan.FromSeconds(session.EndElapsedSeconds - session.CurrentElapsedSeconds)
                : null,
            SessionElapsed = session.CurrentElapsedSeconds > 0
                ? TimeSpan.FromSeconds(session.CurrentElapsedSeconds) : null,
            TrackLengthMeters = session.TrackLengthMeters > 0 ? session.TrackLengthMeters : null
        };
        return true;
    }

    private static TimeSpan? Difference(double? cumulative, double? previous) =>
        cumulative is double c && previous is double p && c > p
            ? ToLapTime(c - p)
            : null;

    private static TimeSpan? ToLapTime(double? seconds) =>
        seconds is > 0 && double.IsFinite(seconds.Value)
            ? TimeSpan.FromSeconds(seconds.Value)
            : null;
}
