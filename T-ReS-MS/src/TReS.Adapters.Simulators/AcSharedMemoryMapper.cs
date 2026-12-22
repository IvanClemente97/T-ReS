using System;
using System.Collections.Generic;
using System.Linq;
using TReS.Domain;

namespace TReS.Adapters.Simulators;

/// <summary>Player-car data decoded from the Kunos acpmf_* pages (AC1 and ACC share the layout family).</summary>
public sealed record AcPlayerData(
    int PhysicsPacketId,
    int GraphicsPacketId,
    int Status,
    int Session,
    string? Track,
    string? Layout,
    string? CarModel,
    string? PlayerName,
    int CompletedLaps,
    int Position,
    int CurrentSectorIndex,
    double NormalizedCarPosition,
    double CarX, double CarY, double CarZ,
    int ActiveCars,
    IReadOnlyList<(int CarId, double X, double Y, double Z)> CarCoordinates,
    int PlayerCarId,
    string? TyreCompound,
    double SessionTimeLeftSeconds,
    double FuelEstimatedLaps,
    double TrackLengthMeters,
    int AirTempC,
    int RoadTempC,
    CarTelemetry PlayerCar);

/// <summary>
/// SPageFilePhysics/SPageFileGraphic/SPageFileStatic with 4-byte packing.
/// ACC graphics carries carCoordinates[60]/carID[60]; AC1 graphics ends after
/// the player's own carCoordinates[3], so the caller declares which game it
/// expects and the mapper never reads rival coordinates from an AC1 page.
/// Fields ACC leaves at zero (inherited AC1 fields) are treated as absent
/// when they are exactly zero where zero is not a plausible live value.
/// </summary>
public static class AcSharedMemoryMapper
{
    public const int PhysicsSize = 796;
    public const int AccGraphicsSize = 1580;
    public const int Ac1GraphicsMinimumSize = 264;
    public const int StaticSize = 820;

    public static bool TryParsePlayer(
        ReadOnlySpan<byte> physics, ReadOnlySpan<byte> graphics, ReadOnlySpan<byte> staticPage,
        bool isAcc, string simulatorId, DateTimeOffset now, out AcPlayerData? data)
    {
        data = null;
        if (physics.Length < PhysicsSize || staticPage.Length < StaticSize) return false;
        if (graphics.Length < (isAcc ? AccGraphicsSize : Ac1GraphicsMinimumSize)) return false;

        var status = Bin.I32(graphics, 4);
        var session = Bin.I32(graphics, 8);
        var completedLaps = Bin.I32(graphics, 132);
        var position = Bin.I32(graphics, 136);
        var lastLapMs = Bin.I32(graphics, 144);
        var bestLapMs = Bin.I32(graphics, 148);
        var sessionTimeLeft = Bin.F32(graphics, 152);
        var currentSectorIndex = Bin.I32(graphics, 164);
        var lastSectorMs = Bin.I32(graphics, 168);
        var numberOfLaps = Bin.I32(graphics, 172);
        var tyreCompound = Bin.Utf16(graphics, 176, 33);
        var normalized = Bin.F32(graphics, 248);

        var carModel = Bin.Utf16(staticPage, 68, 33);
        var track = Bin.Utf16(staticPage, 134, 33);
        var playerName = Join(Bin.Utf16(staticPage, 200, 33), Bin.Utf16(staticPage, 266, 33));
        if (string.IsNullOrWhiteSpace(playerName)) playerName = Bin.Utf16(staticPage, 332, 33);
        var layout = Bin.Utf16(staticPage, 524, 33);
        var trackLength = Bin.F32(staticPage, 520);

        double carX = 0, carY = 0, carZ = 0;
        var coordinates = new List<(int, double, double, double)>();
        var activeCars = 0;
        var playerCarId = -1;
        if (isAcc)
        {
            activeCars = Math.Clamp(Bin.I32(graphics, 252), 0, 60);
            playerCarId = Bin.I32(graphics, 1216);
            for (var i = 0; i < activeCars; i++)
            {
                var x = Bin.F32(graphics, 256 + i * 12);
                var y = Bin.F32(graphics, 260 + i * 12);
                var z = Bin.F32(graphics, 264 + i * 12);
                var carId = Bin.I32(graphics, 976 + i * 4);
                coordinates.Add((carId, x, y, z));
                if (carId == playerCarId) { carX = x; carY = y; carZ = z; }
            }
        }
        else
        {
            carX = Bin.F32(graphics, 248 + 4);
            carY = Bin.F32(graphics, 248 + 8);
            carZ = Bin.F32(graphics, 248 + 12);
            // AC1 graphic: normalizedCarPosition at 248, carCoordinates[3] follows in the
            // short layout documented for AC1 (252/256/260). Guarded by page size above.
            activeCars = 1;
        }

        var gas = Bin.F32(physics, 4);
        var brake = Bin.F32(physics, 8);
        var fuel = Bin.F32(physics, 12);
        var gearRaw = Bin.I32(physics, 16);
        var steer = Bin.F32(physics, 24);
        var speedKmh = Bin.F32(physics, 28);
        var accGx = Bin.F32(physics, 44);
        var accGy = Bin.F32(physics, 48);
        var accGz = Bin.F32(physics, 52);
        var drs = Bin.F32(physics, 200);
        var brakeBias = Bin.F32(physics, 564);

        TelemetryPosition? world = null;
        double? worldX = null, worldY = null, worldZ = null;
        if (Bin.Finite(carX, -100000, 100000) is double px &&
            Bin.Finite(carY, -100000, 100000) is double py &&
            Bin.Finite(carZ, -100000, 100000) is double pz &&
            (Math.Abs(px) > 0.001 || Math.Abs(pz) > 0.001))
        {
            world = new TelemetryPosition(PositionKind.World3D, px, py, pz, null,
                DistanceUnit.Meter, isAcc ? "ACC-world-XYZ" : "AC1-world-XYZ");
            worldX = px; worldY = py; worldZ = pz;
        }

        var player = new CarTelemetry(
            new DriverIdentity($"{simulatorId}-player", Bin.NullIfEmpty(playerName) ?? "Jugador",
                Bin.NullIfEmpty(carModel), null, null, null),
            position > 0 ? position : null,
            null,
            completedLaps >= 0 ? completedLaps : null,
            Bin.LapMilliseconds(lastLapMs),
            Bin.LapMilliseconds(bestLapMs),
            null, worldX, worldY, worldZ, null)
        {
            ParticipantId = $"{simulatorId}-player-car",
            IsPlayer = true,
            Position = world,
            WorldPosition = world,
            LapProgress = Bin.Finite(normalized, 0, 1),
            CurrentSector = currentSectorIndex is >= 0 and <= 2 ? currentSectorIndex + 1 : null,
            Sector1Time = currentSectorIndex == 1 ? Bin.LapMilliseconds(lastSectorMs) : null,
            Sector2Time = currentSectorIndex == 2 ? Bin.LapMilliseconds(lastSectorMs) : null,
            SpeedKmh = Bin.Finite(speedKmh, 0, 500) is double kmh ? (int)Math.Round(kmh) : null,
            Throttle = Bin.Finite(gas, 0, 1),
            Brake = Bin.Finite(brake, 0, 1),
            // Kunos memory gear: 0=R, 1=N, 2=1st. Broadcasting/CSP already use -1/0/1.
            Gear = gearRaw is >= 0 and <= 10 ? gearRaw - 1 : null,
            DrsActive = Bin.Finite(drs, 0, 1) is double d ? d > 0.5 : null,
            TyreCompound = Bin.NullIfEmpty(tyreCompound),
            TyrePressuresBar = Float4(physics, 88, v => v * 0.0689476, 0.5, 5), // psi -> bar
            FuelLiters = Bin.Finite(fuel, 0, 1000),
            FuelRemainingLaps = isAcc && Bin.Has(graphics, 1412, 4)
                ? Bin.Finite(Bin.F32(graphics, 1412), 0, 1000) : null,
            FrontBrakeBiasPercent = Bin.Finite(brakeBias, 0.01, 1) is double bb
                ? (int)Math.Round(bb * 100) : null,
            Steering = Bin.Finite(steer, -10, 10),
            GForceLateral = Bin.Finite(accGx, -10, 10),
            GForceVertical = Bin.Finite(accGy, -10, 10),
            GForceLongitudinal = Bin.Finite(accGz, -10, 10),
            TyreSurfaceTempsC = Float4(physics, 384, v => v, -50, 300),
            TyreInnerTempsC = Float4(physics, 152, v => v, -50, 300),
            BrakeTempsC = Float4(physics, 348, v => v, -50, 1500),
            TyreWearPercent = Float4(physics, 120, v => v, 0, 100),
            InPits = Bin.I32(graphics, 160) != 0 || (isAcc && Bin.I32(graphics, 1236) != 0)
        };

        data = new AcPlayerData(
            Bin.I32(physics, 0), Bin.I32(graphics, 0), status, session,
            Bin.NullIfEmpty(track), Bin.NullIfEmpty(layout), Bin.NullIfEmpty(carModel),
            Bin.NullIfEmpty(playerName), completedLaps, position, currentSectorIndex,
            normalized, carX, carY, carZ, activeCars, coordinates, playerCarId,
            Bin.NullIfEmpty(tyreCompound), sessionTimeLeft,
            isAcc ? Bin.F32(graphics, 1412) : 0,
            trackLength,
            (int)Math.Round(Bin.F32(physics, 288)),
            (int)Math.Round(Bin.F32(physics, 292)),
            player);
        _ = numberOfLaps;
        return status != 0 || !string.IsNullOrWhiteSpace(track);
    }

    public static SessionPhase PhaseFromSession(int session) => session switch
    {
        0 => SessionPhase.Practice,
        1 => SessionPhase.Qualifying,
        2 => SessionPhase.Race,
        3 => SessionPhase.Hotlap,
        4 => SessionPhase.TimeAttack,
        7 or 8 => SessionPhase.Hotlap,
        _ => SessionPhase.Unknown
    };

    private static string Join(string first, string last) =>
        string.Join(" ", new[] { first, last }.Where(s => !string.IsNullOrWhiteSpace(s)));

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
