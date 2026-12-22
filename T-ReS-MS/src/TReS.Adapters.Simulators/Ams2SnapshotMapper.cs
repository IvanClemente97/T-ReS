using System;
using System.Collections.Generic;
using System.Linq;
using TReS.Domain;

namespace TReS.Adapters.Simulators;

/// <summary>
/// Automobilista 2 shared memory ($pcars2$, Project CARS 2 format). Layout
/// from the example header shipped in the game's Support\SharedMemory folder;
/// participant blocks are 100 B (bool padded to 4 B in the C struct as
/// mirrored by community readers: active, name[64], worldPosition[3],
/// currentLapDistance, racePosition, lapsCompleted, currentLap, sector).
/// The viewed participant is the player car for physics fields; rival
/// physics is not in this layout and stays null.
/// </summary>
public static class Ams2SnapshotMapper
{
    public const int SharedMemorySize = 20700;
    public const int SupportedVersion = 14;
    private const int ParticipantOffset = 28;
    private const int ParticipantSize = 100;
    private const int MaxParticipants = 64;

    public static bool TryCreateSnapshot(ReadOnlySpan<byte> data, DateTimeOffset now, out SessionSnapshot? snapshot)
    {
        snapshot = null;
        if (data.Length < SharedMemorySize) return false;
        var version = Bin.U32(data, 0);
        if (version != SupportedVersion) return false;
        var gameState = Bin.U32(data, 8);
        var sessionState = Bin.U32(data, 12);
        var viewed = Bin.I32(data, 20);
        var numParticipants = Math.Clamp(Bin.I32(data, 24), 0, MaxParticipants);
        if (numParticipants == 0 || gameState == 0) return false;

        var trackLocation = Bin.Ascii(data, 6576, 64);
        var trackVariation = Bin.Ascii(data, 6640, 64);
        var translatedLocation = Bin.Ascii(data, 19252, 64);
        var translatedVariation = Bin.Ascii(data, 19316, 64);
        var trackName = Bin.NullIfEmpty(translatedLocation) ?? Bin.NullIfEmpty(trackLocation);
        var layout = Bin.NullIfEmpty(translatedVariation) ?? Bin.NullIfEmpty(trackVariation);
        var trackLength = Bin.Finite(Bin.F32(data, 6704), 1, 100000);
        var lapsInEvent = Bin.U32(data, 6572);

        var cars = new List<CarTelemetry>();
        var usedPositions = new HashSet<int>();
        for (var i = 0; i < numParticipants; i++)
        {
            var p = ParticipantOffset + i * ParticipantSize;
            var active = Bin.U8(data, p) != 0;
            if (!active) continue;
            var name = Bin.Ascii(data, p + 4, 64);
            var x = Bin.F32(data, p + 68);
            var y = Bin.F32(data, p + 72);
            var z = Bin.F32(data, p + 76);
            var lapDistance = Bin.F32(data, p + 80);
            var racePosition = Bin.U32(data, p + 84);
            var lapsCompleted = Bin.U32(data, p + 88);
            var currentSector = Bin.I32(data, p + 96);
            var isPlayer = i == viewed;

            TelemetryPosition? position = null;
            double? worldX = null, worldY = null, worldZ = null;
            if (Bin.Finite(x, -100000, 100000) is double px &&
                Bin.Finite(y, -100000, 100000) is double py &&
                Bin.Finite(z, -100000, 100000) is double pz &&
                (Math.Abs(px) > 0.001 || Math.Abs(pz) > 0.001))
            {
                position = new TelemetryPosition(PositionKind.World3D, px, py, pz, null,
                    DistanceUnit.Meter, "AMS2-world-XYZ");
                worldX = px; worldY = py; worldZ = pz;
            }

            var carName = Bin.Ascii(data, 11056 + i * 64, 64);
            var carClass = Bin.Ascii(data, 15152 + i * 64, 64);
            int? overall = racePosition is > 0 and <= MaxParticipants && usedPositions.Add((int)racePosition)
                ? (int)racePosition : null;

            double? throttle = null, brake = null, steering = null, fuelLiters = null;
            int? gear = null, speed = null, brakeBias = null;
            bool? drs = null;
            string? compound = null;
            IReadOnlyList<double>? pressures = null, surfaceTemps = null, innerTemps = null, brakeTemps = null, wear = null;
            GapMeasurement? interval = null;
            TimeSpan? sector1 = Sector(data, 7408, i), sector2 = Sector(data, 7664, i), sector3 = Sector(data, 7920, i);
            if (isPlayer)
            {
                throttle = Bin.Finite(Bin.F32(data, 6864), 0, 1);
                brake = Bin.Finite(Bin.F32(data, 6860), 0, 1);
                steering = Bin.Finite(Bin.F32(data, 6872), -1, 1);
                // mFuelLevel is a fraction of mFuelCapacity in this layout.
                var fuelLevel = Bin.F32(data, 6840);
                var fuelCapacity = Bin.F32(data, 6844);
                fuelLiters = Bin.Finite(fuelLevel, 0, 1) is double fraction &&
                             Bin.Finite(fuelCapacity, 1, 1000) is double capacity
                    ? fraction * capacity : null;
                var rawGear = Bin.I32(data, 6876);
                gear = rawGear is >= -1 and <= 10 ? rawGear : null;
                var rawSpeed = Bin.F32(data, 6848);
                speed = Bin.Finite(rawSpeed * 3.6, 0, 500) is double kmh ? (int)Math.Round(kmh) : null;
                var bias = Bin.F32(data, 19380);
                brakeBias = Bin.Finite(bias, 0, 1) is double b ? (int)Math.Round(b * 100) : null;
                drs = (Bin.U32(data, 20632) & 16) != 0;
                compound = Bin.NullIfEmpty(Bin.Ascii(data, 19388, 40));
                pressures = Float4(data, 7372, v => v / 100.0, 0, 5); // kPa -> bar
                surfaceTemps = Float4(data, 20600, v => v, -50, 300); // centre
                innerTemps = Float4(data, 7232, v => v, -50, 300);
                brakeTemps = Float4(data, 7184, v => v, -50, 1500);
                wear = Float4(data, 7136, v => v * 100, 0, 100);
                var splitAhead = Bin.F32(data, 6728);
                interval = Bin.Finite(splitAhead, 0.001, 3600) is double gap
                    ? new GapMeasurement(gap, GapKind.TimeToCarAhead, GapUnit.Seconds) : null;
                sector1 = Bin.LapSeconds(Bin.F32(data, 6752)) ?? sector1;
                sector2 = Bin.LapSeconds(Bin.F32(data, 6756)) ?? sector2;
                sector3 = Bin.LapSeconds(Bin.F32(data, 6760)) ?? sector3;
            }

            cars.Add(new CarTelemetry(
                new DriverIdentity($"ams2-driver:{i}", Bin.NullIfEmpty(name) ?? $"Piloto {i + 1}",
                    Bin.NullIfEmpty(carName), null, null, Bin.NullIfEmpty(carClass)),
                overall, null,
                lapsCompleted <= 10000 ? (int)lapsCompleted : null,
                Sector(data, 9200, i),
                Sector(data, 8944, i),
                null, worldX, worldY, worldZ, null)
            {
                ParticipantId = $"ams2-car:{i}",
                IsPlayer = isPlayer,
                Position = position,
                WorldPosition = position,
                IntervalGap = interval,
                Gap = interval,
                LapProgress = trackLength is double length &&
                              Bin.Finite(lapDistance, 0, length) is double dist
                    ? Math.Clamp(dist / length, 0, 1) : null,
                CurrentSector = currentSector is >= 0 and <= 2 ? currentSector + 1 : null,
                Sector1Time = sector1,
                Sector2Time = sector2,
                Sector3Time = sector3,
                BestSector1Time = Sector(data, 8176, i),
                BestSector2Time = Sector(data, 8432, i),
                BestSector3Time = Sector(data, 8688, i),
                SpeedKmh = speed ?? SpeedFromArray(data, i),
                Throttle = throttle,
                Brake = brake,
                Gear = gear,
                DrsActive = drs,
                TyreCompound = compound,
                TyrePressuresBar = pressures,
                FuelLiters = fuelLiters,
                FrontBrakeBiasPercent = brakeBias,
                Steering = steering,
                TyreSurfaceTempsC = surfaceTemps,
                TyreInnerTempsC = innerTemps,
                BrakeTempsC = brakeTemps,
                TyreWearPercent = wear,
                InPits = Bin.U32(data, 9776 + i * 4) != 0
            });
        }

        if (cars.Count == 0) return false;
        var phase = sessionState switch
        {
            1 or 2 => SessionPhase.Practice,
            3 => SessionPhase.Qualifying,
            4 => SessionPhase.Warmup,
            5 => SessionPhase.Race,
            6 => SessionPhase.TimeAttack,
            _ => SessionPhase.Unknown
        };
        var remaining = Bin.F32(data, 6740);
        snapshot = new SessionSnapshot("ams2", trackName, layout, now,
            cars.OrderBy(c => c.OverallPosition ?? int.MaxValue).ToArray())
        {
            TrackId = trackName is null ? null : layout is null ? trackName : $"{trackName}:{layout}",
            SessionId = $"ams2:{trackName}:{layout}:{sessionState}",
            Phase = phase,
            TotalLaps = lapsInEvent is > 0 and < 10000 ? (int)lapsInEvent : null,
            TrackLengthMeters = trackLength,
            SessionTimeRemaining = Bin.Finite(remaining, 0, 86400) is double r ? TimeSpan.FromSeconds(r) : null,
            AirTemperatureC = Bin.Finite(Bin.F32(data, 7292), -50, 80) is double a ? (int)Math.Round(a) : null,
            TrackTemperatureC = Bin.Finite(Bin.F32(data, 7296), -50, 100) is double t ? (int)Math.Round(t) : null,
            WeatherLabel = Bin.Finite(Bin.F32(data, 7300), 0.05, 1) is not null ? "Lluvia" : null,
            FlagLabel = Bin.U32(data, 6800) switch
            {
                1 => "Bandera verde",
                2 => "Bandera azul",
                5 => "Bandera roja",
                6 or 7 => "Bandera amarilla",
                11 => "Bandera a cuadros",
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

    private static TimeSpan? Sector(ReadOnlySpan<byte> data, int baseOffset, int index) =>
        Bin.LapSeconds(Bin.F32(data, baseOffset + index * 4));

    private static int? SpeedFromArray(ReadOnlySpan<byte> data, int index)
    {
        var ms = Bin.F32(data, 10800 + index * 4);
        return Bin.Finite(ms * 3.6, 0, 500) is double kmh ? (int)Math.Round(kmh) : null;
    }

    private static IReadOnlyList<double>? Float4(ReadOnlySpan<byte> data, int offset,
        Func<double, double> convert, double min, double max)
    {
        var values = new double[4];
        for (var i = 0; i < 4; i++)
        {
            if (Bin.Finite(convert(Bin.F32(data, offset + i * 4)), min, max) is not double value)
                return null;
            values[i] = value;
        }
        return values;
    }
}
