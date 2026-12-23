using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using TReS.Domain;

namespace TReS.Adapters.Simulators;

/// <summary>
/// Parser for the T-ReS CSP Lua app datagrams (JSON, schema "tres-csp" v1).
/// The Lua app only reads ac.getCar/ac.getSim and emits; it never touches the
/// car. Unknown fields are ignored, missing fields stay null ("—" in UI).
/// </summary>
public static class CspSnapshotParser
{
    public const int MaximumDatagramBytes = 256 * 1024;
    public const int MaximumCars = 60;

    public static bool TryParse(ReadOnlySpan<byte> payload, DateTimeOffset now, out SessionSnapshot? snapshot)
    {
        snapshot = null;
        if (payload.Length is 0 or > MaximumDatagramBytes) return false;
        try
        {
            using var doc = JsonDocument.Parse(payload.ToArray());
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object) return false;
            if (GetString(root, "schema") != "tres-csp") return false;
            if (GetInt(root, "version") != 1) return false;
            if (!root.TryGetProperty("cars", out var carsElement) ||
                carsElement.ValueKind != JsonValueKind.Array) return false;

            var cars = new List<CarTelemetry>();
            var usedPositions = new HashSet<int>();
            foreach (var element in carsElement.EnumerateArray())
            {
                if (cars.Count >= MaximumCars) break;
                var index = GetInt(element, "index") ?? cars.Count;
                var name = GetString(element, "driverName");
                var carName = GetString(element, "carName");
                var position = GetInt(element, "position");
                var x = GetDouble(element, "x");
                var y = GetDouble(element, "y");
                var z = GetDouble(element, "z");
                TelemetryPosition? world = null;
                double? worldX = null, worldY = null, worldZ = null;
                if (x is double px && y is double py && z is double pz &&
                    Bin.Finite(px, -100000, 100000) is not null &&
                    Bin.Finite(py, -100000, 100000) is not null &&
                    Bin.Finite(pz, -100000, 100000) is not null &&
                    (Math.Abs(px) > 0.001 || Math.Abs(pz) > 0.001))
                {
                    world = new TelemetryPosition(PositionKind.World3D, px, py, pz, null,
                        DistanceUnit.Meter, "AC1-CSP-world-XYZ");
                    worldX = px; worldY = py; worldZ = pz;
                }
                var bestMs = GetDouble(element, "bestLapMs");
                var lastMs = GetDouble(element, "lastLapMs");
                cars.Add(new CarTelemetry(
                    new DriverIdentity($"ac1-csp-driver:{index}",
                        Bin.NullIfEmpty(name) ?? $"Piloto {index + 1}",
                        Bin.NullIfEmpty(carName), null, null, GetString(element, "carClass")),
                    position is > 0 && usedPositions.Add(position.Value) ? position : null,
                    null,
                    GetInt(element, "lapCount") is int laps && laps >= 0 ? laps : null,
                    lastMs is double lm ? Bin.LapMilliseconds(lm) : null,
                    bestMs is double bm ? Bin.LapMilliseconds(bm) : null,
                    null, worldX, worldY, worldZ, null)
                {
                    ParticipantId = $"ac1-csp-car:{index}",
                    IsPlayer = index == 0 || GetBool(element, "isPlayer") == true,
                    Position = world,
                    WorldPosition = world,
                    LapProgress = GetDouble(element, "spline") is double spline
                        ? Bin.Finite(spline, 0, 1) : null,
                    SpeedKmh = GetDouble(element, "speedKmh") is double kmh &&
                               Bin.Finite(kmh, 0, 500) is double validKmh
                        ? (int)Math.Round(validKmh) : null,
                    Throttle = GetDouble(element, "gas") is double gas ? Bin.Finite(gas, 0, 1) : null,
                    Brake = GetDouble(element, "brake") is double brake ? Bin.Finite(brake, 0, 1) : null,
                    Gear = GetInt(element, "gear") is int gear && gear is >= -1 and <= 10 ? gear : null,
                    InPits = GetBool(element, "inPitlane")
                });
            }
            if (cars.Count == 0) return false;

            var track = GetString(root, "track");
            var layout = GetString(root, "layout");
            var sessionType = GetString(root, "sessionType");
            snapshot = new SessionSnapshot("assetto_corsa_2014", Bin.NullIfEmpty(track),
                Bin.NullIfEmpty(layout), now,
                cars.OrderBy(c => c.OverallPosition ?? int.MaxValue).ToArray())
            {
                TrackId = track is null ? null : layout is null ? track : $"{track}:{layout}",
                SessionId = $"ac1-csp:{track}:{sessionType}",
                Phase = sessionType?.ToLowerInvariant() switch
                {
                    "race" => SessionPhase.Race,
                    "qualify" or "qualifying" => SessionPhase.Qualifying,
                    "practice" => SessionPhase.Practice,
                    "hotlap" => SessionPhase.Hotlap,
                    "timeattack" or "time_attack" => SessionPhase.TimeAttack,
                    _ => SessionPhase.Unknown
                },
                TrackLengthMeters = GetDouble(root, "trackLengthMeters") is double length
                    ? Bin.Finite(length, 1, 100000) : null,
                SessionTimeRemaining = GetDouble(root, "sessionTimeLeftSeconds") is double left &&
                                       Bin.Finite(left, 0, 86400) is double validLeft
                    ? TimeSpan.FromSeconds(validLeft) : null
            };
            if (TelemetrySnapshotValidator.Validate(snapshot, now, TimeSpan.FromSeconds(2)).Count > 0)
            {
                snapshot = null;
                return false;
            }
            return true;
        }
        catch (JsonException)
        {
            return false;
        }
    }

    private static string? GetString(JsonElement element, string name) =>
        element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String
            ? value.GetString() : null;

    private static int? GetInt(JsonElement element, string name) =>
        element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.Number &&
        value.TryGetInt32(out var result) ? result : null;

    private static double? GetDouble(JsonElement element, string name) =>
        element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.Number &&
        value.TryGetDouble(out var result) && double.IsFinite(result) ? result : null;

    private static bool? GetBool(JsonElement element, string name) =>
        element.TryGetProperty(name, out var value) &&
        value.ValueKind is JsonValueKind.True or JsonValueKind.False ? value.GetBoolean() : null;
}
