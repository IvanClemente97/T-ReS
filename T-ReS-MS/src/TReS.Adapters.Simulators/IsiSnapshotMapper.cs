using System;
using System.Collections.Generic;
using System.Linq;
using TReS.Domain;

namespace TReS.Adapters.Simulators;

/// <summary>
/// ISI-family scoring/telemetry layout shared by Le Mans Ultimate native
/// shared memory (LMU_Data, header in the game's Support\SharedMemoryInterface)
/// and the rFactor 2 Shared Memory Map plugin buffers. Offsets were derived
/// from the documented struct field order with 4-byte packing; the mapper
/// refuses buffers smaller than the layout instead of reading garbage.
/// Sector fields are cumulative (mBestSector2 includes sector 1), so sector
/// 2/3 are differences and stay null when the cumulative values are absent.
/// </summary>
public static class IsiSnapshotMapper
{
    public const int LmuObjectSize = 329008;
    public const int Rf2ScoringSize = 76352;
    public const int Rf2TelemetrySize = 245776;

    private const int ScoringInfoSize = 560;
    private const int VehicleScoringSize = 592;
    private const int VehicleTelemetrySize = 1920;
    private const int WheelSize = 264;

    public static bool TryCreateLmuNative(ReadOnlySpan<byte> data, DateTimeOffset now, out SessionSnapshot? snapshot)
    {
        snapshot = null;
        if (data.Length < LmuObjectSize) return false;
        var scoringInfo = 1640;
        var vehScoring = scoringInfo + 576;
        var telemetryHeader = 129320;
        var telemInfo = telemetryHeader + 8;
        var active = Bin.U8(data, telemetryHeader);
        var playerIdx = Bin.U8(data, telemetryHeader + 1);
        var playerHasVehicle = Bin.U8(data, telemetryHeader + 2) != 0;
        return TryCreate("lmu", data, scoringInfo, vehScoring, 104,
            data, telemInfo, Math.Min(active, (byte)104), playerHasVehicle ? playerIdx : -1,
            "LMU-nativo-XYZ", now, out snapshot);
    }

    public static bool TryCreateRf2(ReadOnlySpan<byte> scoring, ReadOnlySpan<byte> telemetry,
        DateTimeOffset now, out SessionSnapshot? snapshot)
    {
        snapshot = null;
        if (scoring.Length < Rf2ScoringSize) return false;
        if (!VersionCoherent(scoring)) return false;
        var hasTelemetry = telemetry.Length >= Rf2TelemetrySize && VersionCoherent(telemetry);
        var telemetryCount = hasTelemetry ? Math.Clamp(Bin.I32(telemetry, 12), 0, 128) : 0;
        return TryCreate("rf2", scoring, 16, 576, 128,
            hasTelemetry ? telemetry : ReadOnlySpan<byte>.Empty, 16, telemetryCount, -1,
            "rF2-plugin-XYZ", now, out snapshot);
    }

    /// <summary>rF2 plugin buffers carry begin/end version counters; a torn read is discarded.</summary>
    public static bool VersionCoherent(ReadOnlySpan<byte> buffer) =>
        buffer.Length >= 8 && Bin.U32(buffer, 0) == Bin.U32(buffer, 4);

    private static bool TryCreate(
        string simulatorId,
        ReadOnlySpan<byte> scoring, int scoringInfo, int vehScoring, int maxVehicles,
        ReadOnlySpan<byte> telemetry, int telemInfo, int telemetryCount, int playerTelemetryIndex,
        string coordinateSystem, DateTimeOffset now, out SessionSnapshot? snapshot)
    {
        snapshot = null;
        if (!Bin.Has(scoring, scoringInfo, ScoringInfoSize)) return false;
        var trackName = Bin.Ascii(scoring, scoringInfo, 64);
        var session = Bin.I32(scoring, scoringInfo + 64);
        var currentEt = Bin.F64(scoring, scoringInfo + 72);
        var endEt = Bin.F64(scoring, scoringInfo + 80);
        var maxLaps = Bin.I32(scoring, scoringInfo + 88);
        var lapDist = Bin.F64(scoring, scoringInfo + 96);
        var numVehicles = Math.Clamp(Bin.I32(scoring, scoringInfo + 112), 0, maxVehicles);
        var gamePhase = Bin.U8(scoring, scoringInfo + 116);
        var raining = Bin.F64(scoring, scoringInfo + 232);
        var ambient = Bin.F64(scoring, scoringInfo + 240);
        var trackTemp = Bin.F64(scoring, scoringInfo + 248);
        if (numVehicles == 0 || string.IsNullOrWhiteSpace(trackName)) return false;
        if (!Bin.Has(scoring, vehScoring, numVehicles * VehicleScoringSize)) return false;

        // Telemetry matched to scoring by slot id (mID), never by array order alone.
        var telemetryById = new Dictionary<int, int>();
        for (var i = 0; i < telemetryCount; i++)
        {
            var offset = telemInfo + i * VehicleTelemetrySize;
            if (!Bin.Has(telemetry, offset, VehicleTelemetrySize)) break;
            var id = Bin.I32(telemetry, offset);
            if (!telemetryById.ContainsKey(id)) telemetryById[id] = offset;
        }

        var cars = new List<CarTelemetry>(numVehicles);
        var usedPositions = new HashSet<int>();
        for (var i = 0; i < numVehicles; i++)
        {
            var v = vehScoring + i * VehicleScoringSize;
            var id = Bin.I32(scoring, v);
            var driverName = Bin.Ascii(scoring, v + 4, 32);
            var vehicleName = Bin.Ascii(scoring, v + 36, 64);
            var totalLaps = Bin.I16(scoring, v + 100);
            var sectorRaw = Bin.I8(scoring, v + 102);
            var lapDistance = Bin.F64(scoring, v + 104);
            var bestS1 = Bin.F64(scoring, v + 128);
            var bestS12 = Bin.F64(scoring, v + 136);
            var bestLap = Bin.F64(scoring, v + 144);
            var lastS1 = Bin.F64(scoring, v + 152);
            var lastS12 = Bin.F64(scoring, v + 160);
            var lastLap = Bin.F64(scoring, v + 168);
            var pitStops = Bin.I16(scoring, v + 192);
            var isPlayer = Bin.U8(scoring, v + 196) != 0;
            var inPits = Bin.U8(scoring, v + 198) != 0;
            var place = Bin.U8(scoring, v + 199);
            var vehicleClass = Bin.Ascii(scoring, v + 200, 32);
            var timeBehindNext = Bin.F64(scoring, v + 232);
            var lapsBehindNext = Bin.I32(scoring, v + 240);
            var timeBehindLeader = Bin.F64(scoring, v + 248);
            var lapsBehindLeader = Bin.I32(scoring, v + 256);
            var x = Bin.F64(scoring, v + 272);
            var y = Bin.F64(scoring, v + 280);
            var z = Bin.F64(scoring, v + 288);
            var velX = Bin.F64(scoring, v + 296);
            var velY = Bin.F64(scoring, v + 304);
            var velZ = Bin.F64(scoring, v + 312);
            var pitGroup = Bin.Ascii(scoring, v + 488, 24);
            var fuelFraction = Bin.U8(scoring, v + 586);

            if (string.IsNullOrWhiteSpace(driverName) && string.IsNullOrWhiteSpace(vehicleName) && place == 0)
                continue;

            TelemetryPosition? position = null;
            double? worldX = null, worldY = null, worldZ = null;
            if (Bin.Finite(x, -100000, 100000) is double px &&
                Bin.Finite(y, -100000, 100000) is double py &&
                Bin.Finite(z, -100000, 100000) is double pz &&
                (Math.Abs(px) > 0.001 || Math.Abs(pz) > 0.001))
            {
                position = new TelemetryPosition(PositionKind.World3D, px, py, pz, null,
                    DistanceUnit.Meter, coordinateSystem);
                worldX = px; worldY = py; worldZ = pz;
            }

            var speed = SpeedKmh(velX, velY, velZ);
            double? throttle = null, brake = null, steering = null, fuelLiters = null;
            int? gear = null;
            bool? drs = null;
            string? compound = null;
            IReadOnlyList<double>? pressures = null, surfaceTemps = null, innerTemps = null, brakeTemps = null, wear = null;
            int? brakeBias = null;
            double? virtualEnergy = null;

            if (telemetryById.TryGetValue(id, out var t))
            {
                // TelemInfoV01 is #pragma pack(4): mGear 352, mEngineRPM 356,
                // mUnfilteredThrottle 388, brake 396, steering 404, mFuel 524.
                // The old +8/+44 offsets read filtered/clutch channels, which
                // is why the LMU lap trace showed wrong pedals and gear.
                gear = Bin.I32(telemetry, t + 352) is int g && g is >= -1 and <= 10 ? g : null;
                throttle = Bin.Finite(Bin.F64(telemetry, t + 388), 0, 1);
                brake = Bin.Finite(Bin.F64(telemetry, t + 396), 0, 1);
                steering = Bin.Finite(Bin.F64(telemetry, t + 404), -1, 1);
                fuelLiters = Bin.Finite(Bin.F64(telemetry, t + 524), 0, 1000);
                var rearBrakeBias = Bin.F64(telemetry, t + 680);
                if (Bin.Finite(rearBrakeBias, 0, 1) is double rb)
                    brakeBias = (int)Math.Round((1 - rb) * 100);
                drs = Bin.U8(telemetry, t + 633) != 0;
                compound = Bin.NullIfEmpty(Bin.Ascii(telemetry, t + 636, 18));
                if (simulatorId == "lmu")
                {
                    var ve = Bin.F32(telemetry, t + 792);
                    virtualEnergy = Bin.Finite(ve, 0, 1) is double vef ? vef * 100 : null;
                }
                pressures = WheelValues(telemetry, t, 120, v2 => v2 / 100.0, 0, 5); // kPa -> bar
                surfaceTemps = WheelValues(telemetry, t, 128 + 8, v2 => v2 - 273.15, -50, 300); // centre, Kelvin
                innerTemps = WheelValues(telemetry, t, 208, v2 => v2 - 273.15, -50, 300);
                brakeTemps = WheelValues(telemetry, t, 24, v2 => v2, -50, 1500);
                wear = WheelValues(telemetry, t, 152, v2 => v2 * 100, 0, 100);
                _ = playerTelemetryIndex; // scoring mIsPlayer is the identity source
            }

            var leaderGap = Gap(timeBehindLeader, lapsBehindLeader, GapKind.TimeToLeader, place);
            var intervalGap = Gap(timeBehindNext, lapsBehindNext, GapKind.TimeToCarAhead, place);
            int? overall = place > 0 && usedPositions.Add(place) ? place : null;

            cars.Add(new CarTelemetry(
                new DriverIdentity(
                    $"{simulatorId}-driver:{id}:{i}",
                    Bin.NullIfEmpty(driverName) ?? $"Piloto {i + 1}",
                    Bin.NullIfEmpty(vehicleName),
                    null,
                    Bin.NullIfEmpty(pitGroup),
                    Bin.NullIfEmpty(vehicleClass)),
                overall,
                null,
                totalLaps >= 0 ? totalLaps : null,
                Bin.LapSeconds(lastLap),
                Bin.LapSeconds(bestLap),
                leaderGap is { Unit: GapUnit.Seconds } ? TimeSpan.FromSeconds(leaderGap.Value) : null,
                worldX, worldY, worldZ,
                null)
            {
                // Same identity as LMU-Socket (lmu-entry:{id}) so switching
                // source mid-session does not duplicate participants.
                ParticipantId = simulatorId == "lmu" ? $"lmu-entry:{id}" : $"{simulatorId}-car:{id}:{i}",
                IsPlayer = isPlayer,
                Position = position,
                WorldPosition = position,
                Gap = leaderGap,
                LeaderGap = leaderGap,
                IntervalGap = intervalGap,
                LapProgress = Bin.Finite(lapDist, 1, 100000) is double trackLength &&
                              Bin.Finite(lapDistance, 0, trackLength * 1.02) is double dist
                    ? Math.Clamp(dist / trackLength, 0, 1)
                    : null,
                CurrentSector = sectorRaw switch { 0 => 3, 1 => 1, 2 => 2, _ => null },
                Sector1Time = Bin.LapSeconds(lastS1),
                Sector2Time = Difference(lastS12, lastS1),
                Sector3Time = Difference(lastLap, lastS12),
                BestSector1Time = Bin.LapSeconds(bestS1),
                BestSector2Time = Difference(bestS12, bestS1),
                // No real best S3 in ISI scoring: best fields come from
                // different laps, so bestLap-bestS12 would be invented.
                BestSector3Time = null,
                SpeedKmh = speed,
                Throttle = throttle,
                Brake = brake,
                Gear = gear,
                DrsActive = drs,
                TyreCompound = compound,
                TyrePressuresBar = pressures,
                PitStops = pitStops >= 0 ? pitStops : null,
                FuelLiters = fuelLiters,
                FuelFractionPercent = fuelFraction > 0 ? fuelFraction / 255.0 * 100 : null,
                VirtualEnergyPercent = virtualEnergy,
                FrontBrakeBiasPercent = brakeBias,
                Steering = steering,
                TyreSurfaceTempsC = surfaceTemps,
                TyreInnerTempsC = innerTemps,
                BrakeTempsC = brakeTemps,
                TyreWearPercent = wear,
                InPits = inPits
            });
        }

        if (cars.Count == 0) return false;
        var phase = gamePhase == 8 ? SessionPhase.Finished : session switch
        {
            >= 10 and <= 13 => SessionPhase.Race,
            >= 5 and <= 8 => SessionPhase.Qualifying,
            9 => SessionPhase.Warmup,
            >= 0 and <= 4 => SessionPhase.Practice,
            _ => SessionPhase.Unknown
        };

        snapshot = new SessionSnapshot(simulatorId, Bin.NullIfEmpty(trackName), null, now,
            GapDerivation.DeriveIntervals(cars.OrderBy(c => c.OverallPosition ?? int.MaxValue).ToArray()))
        {
            TrackId = Bin.NullIfEmpty(trackName),
            SessionId = $"{simulatorId}:{trackName}:{session}",
            Phase = phase,
            TotalLaps = maxLaps is > 0 and < 10000 ? maxLaps : null,
            TrackLengthMeters = Bin.Finite(lapDist, 1, 100000),
            SessionTimeRemaining = Bin.Finite(endEt - currentEt, 0, 86400) is double remaining
                ? TimeSpan.FromSeconds(remaining) : null,
            SessionElapsed = Bin.Finite(currentEt, 0, 86400) is double elapsed
                ? TimeSpan.FromSeconds(elapsed) : null,
            AirTemperatureC = Bin.Finite(ambient, -50, 80) is double a ? (int)Math.Round(a) : null,
            TrackTemperatureC = Bin.Finite(trackTemp, -50, 100) is double tt ? (int)Math.Round(tt) : null,
            WeatherLabel = Bin.Finite(raining, 0.05, 1) is not null ? "Lluvia" : null,
            FlagLabel = gamePhase switch
            {
                5 => "Bandera verde",
                6 => "Safety car / bandera amarilla general",
                7 => "Sesión detenida",
                8 => "Sesión finalizada",
                _ => null
            }
        };

        if (TelemetrySnapshotValidator.Validate(snapshot, now, TimeSpan.FromSeconds(2)).Count > 0)
        {
            snapshot = null;
            return false;
        }
        return true;
    }

    private static GapMeasurement? Gap(double seconds, int laps, GapKind kind, int place)
    {
        if (place <= 1 && kind == GapKind.TimeToLeader) return null;
        if (laps > 0 && laps < 1000 && kind == GapKind.TimeToLeader)
            return new GapMeasurement(laps, GapKind.LapsToLeader, GapUnit.Laps);
        return Bin.Finite(seconds, 0, 3600) is double value && value > 0
            ? new GapMeasurement(value, kind, GapUnit.Seconds)
            : null;
    }

    private static TimeSpan? Difference(double cumulative, double previous) =>
        Bin.LapSeconds(cumulative) is not null && Bin.LapSeconds(previous) is not null && cumulative > previous
            ? Bin.LapSeconds(cumulative - previous)
            : null;

    private static int? SpeedKmh(double x, double y, double z)
    {
        if (!double.IsFinite(x) || !double.IsFinite(y) || !double.IsFinite(z)) return null;
        var kmh = Math.Sqrt(x * x + y * y + z * z) * 3.6;
        return kmh is >= 0 and <= 500 ? (int)Math.Round(kmh) : null;
    }

    private static IReadOnlyList<double>? WheelValues(
        ReadOnlySpan<byte> telemetry, int vehicle, int wheelFieldOffset,
        Func<double, double> convert, double min, double max)
    {
        var values = new double[4];
        for (var wheel = 0; wheel < 4; wheel++)
        {
            var offset = vehicle + 864 + wheel * WheelSize + wheelFieldOffset;
            var raw = Bin.F64(telemetry, offset);
            if (Bin.Finite(convert(raw), min, max) is not double value) return null;
            values[wheel] = value;
        }
        return values;
    }
}
