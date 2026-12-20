using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading;
using System.Threading.Tasks;
using System.Text.RegularExpressions;
using TReS.Domain;
using TReS.Telemetry;

namespace TReS.Adapters.AC1;

public sealed class Ac1BridgeSnapshotDto
{
    [JsonPropertyName("protocol_version")] public int ProtocolVersion { get; set; }
    [JsonPropertyName("simulator")] public string? Simulator { get; set; }
    [JsonPropertyName("published_at_unix_s")] public double PublishedAtUnixSeconds { get; set; }
    [JsonPropertyName("track")] public string? Track { get; set; }
    [JsonPropertyName("layout")] public string? Layout { get; set; }
    [JsonPropertyName("session_type")] public string? SessionType { get; set; }
    [JsonPropertyName("cars")] public List<Ac1BridgeCarDto>? Cars { get; set; }
}

public sealed class Ac1BridgeCarDto
{
    [JsonPropertyName("car_id")] public int CarId { get; set; }
    [JsonPropertyName("is_player")] public bool IsPlayer { get; set; }
    [JsonPropertyName("driver_name")] public string? DriverName { get; set; }
    [JsonPropertyName("car_name")] public string? CarName { get; set; }
    [JsonPropertyName("display_name")] public string? DisplayName { get; set; }
    [JsonPropertyName("lap_count")] public int LapCount { get; set; }
    [JsonPropertyName("official_position")] public int? OfficialPosition { get; set; }
    [JsonPropertyName("realtime_position")] public int? RealtimePosition { get; set; }
    [JsonPropertyName("best_lap_time_ms")] public int? BestLapTimeMilliseconds { get; set; }
    [JsonPropertyName("world_x")] public double? WorldX { get; set; }
    [JsonPropertyName("world_z")] public double? WorldZ { get; set; }
    [JsonPropertyName("track_position")] public double? TrackPosition { get; set; }
    [JsonPropertyName("brand")] public string? Brand { get; set; }
    [JsonPropertyName("vehicle_class")] public string? VehicleClass { get; set; }
    [JsonPropertyName("team_name")] public string? TeamName { get; set; }
    [JsonPropertyName("team_color")] public string? TeamColor { get; set; }
    [JsonPropertyName("gap_to_leader_ms")] public double? GapToLeaderMilliseconds { get; set; }
    [JsonPropertyName("interval_ms")] public double? IntervalMilliseconds { get; set; }
}

/// <summary>Reads the atomic JSON snapshot emitted by the existing Assetto Corsa in-game Python bridge.</summary>
public sealed class Ac1JsonTelemetryAdapter : ITelemetryAdapter
{
    private const int MaximumSnapshotBytes = 256 * 1024;
    private const int MaximumCars = 60;
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = false
    };

    private readonly string _snapshotPath;
    private readonly TimeSpan _maximumAge;
    private string? _lastError;
    private long _samplesRead;
    private long _samplesRejected;
    private long _lastSampleTicks;

    public Ac1JsonTelemetryAdapter(string snapshotPath, TimeSpan? maximumAge = null)
    {
        if (string.IsNullOrWhiteSpace(snapshotPath))
            throw new ArgumentException("AC1 snapshot path is required.", nameof(snapshotPath));
        _snapshotPath = Path.GetFullPath(snapshotPath);
        _maximumAge = maximumAge ?? TimeSpan.FromSeconds(1);
        if (_maximumAge <= TimeSpan.Zero)
            throw new ArgumentOutOfRangeException(nameof(maximumAge));
    }

    public string SimulatorId => "assetto_corsa_2014";
    public string DisplayName => "Assetto Corsa (2014)";
    public AdapterConnectionState State { get; private set; } = AdapterConnectionState.Disconnected;
    public string? LastError => _lastError;
    public long SamplesRead => Interlocked.Read(ref _samplesRead);
    public long SamplesRejected => Interlocked.Read(ref _samplesRejected);
    public DateTimeOffset? LastSampleAt => ReadTimestamp(ref _lastSampleTicks);

    public Task StartAsync(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        State = File.Exists(_snapshotPath)
            ? AdapterConnectionState.Connected
            : AdapterConnectionState.Connecting;
        return Task.CompletedTask;
    }

    public async ValueTask<SessionSnapshot?> ReadLatestAsync(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (!File.Exists(_snapshotPath))
        {
            _lastError = $"AC1 bridge snapshot not found: {_snapshotPath}";
            State = AdapterConnectionState.Connecting;
            return null;
        }

        try
        {
            await using var stream = new FileStream(
                _snapshotPath, FileMode.Open, FileAccess.Read,
                FileShare.ReadWrite | FileShare.Delete,
                16 * 1024, FileOptions.Asynchronous | FileOptions.SequentialScan);

            if (stream.Length is <= 0 or > MaximumSnapshotBytes)
                throw new InvalidDataException("AC1 bridge snapshot size is invalid.");

            var dto = await JsonSerializer.DeserializeAsync<Ac1BridgeSnapshotDto>(
                stream, JsonOptions, cancellationToken).ConfigureAwait(false);

            if (dto is null || dto.ProtocolVersion != 1 ||
                !string.Equals(dto.Simulator, SimulatorId, StringComparison.Ordinal) ||
                dto.Cars is null || dto.Cars.Count is 0 or > MaximumCars ||
                !double.IsFinite(dto.PublishedAtUnixSeconds) || dto.PublishedAtUnixSeconds <= 0)
                throw new InvalidDataException("AC1 bridge snapshot header or payload is invalid.");

            var timestamp = DateTimeOffset.FromUnixTimeMilliseconds(
                checked((long)Math.Round(dto.PublishedAtUnixSeconds * 1000.0)));
            var now = DateTimeOffset.UtcNow;
            if (!TelemetryFreshness.IsFresh(timestamp, now, _maximumAge))
            {
                Interlocked.Increment(ref _samplesRejected);
                _lastError = "AC1 bridge snapshot is stale.";
                State = AdapterConnectionState.Connected;
                return null;
            }

            var cars = new List<CarTelemetry>(dto.Cars.Count);
            foreach (var source in dto.Cars)
            {
                if (source.CarId is < 0 or >= MaximumCars || source.LapCount < 0)
                    throw new InvalidDataException("AC1 bridge contains an invalid car id or lap count.");

                var driverName = Clean(source.DriverName) ?? $"Car {source.CarId}";
                var carModel = Clean(source.DisplayName) ?? Clean(source.CarName);
                var driverKey = Regex.Replace(driverName.Trim().ToUpperInvariant(), @"\s+", " ");
                var position = CreatePosition(source);
                var leaderGap = ValidGap(source.GapToLeaderMilliseconds, GapKind.TimeToLeader);
                var intervalGap = ValidGap(source.IntervalMilliseconds, GapKind.TimeToCarAhead);

                cars.Add(new CarTelemetry(
                    new DriverIdentity(
                        $"ac1-driver:{source.CarId}:{driverKey}",
                        driverName,
                        carModel,
                        Clean(source.Brand),
                        Clean(source.TeamName),
                        Clean(source.VehicleClass)),
                    ValidPosition(source.OfficialPosition) ?? ValidPosition(source.RealtimePosition),
                    null,
                    source.LapCount,
                    null,
                    ValidLapTime(source.BestLapTimeMilliseconds),
                    leaderGap is null ? null : TimeSpan.FromSeconds(leaderGap.Value),
                    null,
                    null,
                    null,
                    ValidColor(source.TeamColor))
                {
                    ParticipantId = $"ac1-car:{source.CarId}",
                    IsPlayer = source.IsPlayer,
                    Position = position,
                    Gap = leaderGap,
                    LeaderGap = leaderGap,
                    IntervalGap = intervalGap,
                    WorldPosition = position?.Kind == PositionKind.TrackLocal2D ? position : null,
                    LapProgress = source.TrackPosition is double trackProgress &&
                            double.IsFinite(trackProgress) && trackProgress is >= 0 and <= 1
                        ? trackProgress
                        : null
                });
            }

            var snapshot = new SessionSnapshot(
                SimulatorId, Clean(dto.Track), Clean(dto.Layout), timestamp,
                GapDerivation.DeriveIntervals(cars))
            {
                TrackId = BuildTrackId(dto.Track, dto.Layout),
                Phase = SessionPhase.Unknown
            };

            var issues = TelemetrySnapshotValidator.Validate(snapshot, now, _maximumAge);
            if (issues.Count > 0)
                throw new InvalidDataException(string.Join("; ", issues.Select(issue => issue.Message)));

            _lastError = null;
            Interlocked.Increment(ref _samplesRead);
            Interlocked.Exchange(ref _lastSampleTicks, timestamp.UtcDateTime.Ticks);
            State = AdapterConnectionState.Connected;
            return snapshot;
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException or JsonException or ArgumentException or OverflowException)
        {
            Interlocked.Increment(ref _samplesRejected);
            _lastError = ex.Message;
            State = AdapterConnectionState.Faulted;
            return null;
        }
    }

    public Task StopAsync(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        State = AdapterConnectionState.Disconnected;
        return Task.CompletedTask;
    }

    public ValueTask DisposeAsync()
    {
        State = AdapterConnectionState.Disconnected;
        return ValueTask.CompletedTask;
    }

    private static DateTimeOffset? ReadTimestamp(ref long ticks)
    {
        var value = Interlocked.Read(ref ticks);
        return value == 0 ? null : new DateTimeOffset(value, TimeSpan.Zero);
    }

    private static TelemetryPosition? CreatePosition(Ac1BridgeCarDto car)
    {
        if (car.WorldX is double x && car.WorldZ is double z &&
            double.IsFinite(x) && double.IsFinite(z) &&
            Math.Abs(x) <= 100000 && Math.Abs(z) <= 100000)
            return new TelemetryPosition(PositionKind.TrackLocal2D, x, z, null,
                null, DistanceUnit.Meter, "AC1-world-XZ");

        if (car.TrackPosition is double progress && double.IsFinite(progress) && progress is >= 0 and <= 1)
            return new TelemetryPosition(PositionKind.TrackProgress, null, null, null,
                progress, null, "AC1-normalized-spline");

        return null;
    }

    private static GapMeasurement? ValidGap(double? milliseconds, GapKind kind) =>
        milliseconds is double value && double.IsFinite(value) && value >= 0 && value <= 3_600_000
            ? new GapMeasurement(value / 1000.0, kind, GapUnit.Seconds)
            : null;

    private static int? ValidPosition(int? position) => position is > 0 and <= MaximumCars ? position : null;

    private static TimeSpan? ValidLapTime(int? milliseconds) =>
        milliseconds is > 0 and <= 600000 ? TimeSpan.FromMilliseconds(milliseconds.Value) : null;

    private static string? ValidColor(string? color) =>
        color is not null && Regex.IsMatch(color, "^#[0-9A-Fa-f]{6}$")
            ? color.ToUpperInvariant()
            : null;

    private static string? Clean(string? value) =>
        string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    private static string? BuildTrackId(string? track, string? layout)
    {
        var cleanTrack = Clean(track);
        var cleanLayout = Clean(layout);
        if (cleanTrack is null)
            return null;
        return cleanLayout is null ? cleanTrack : $"{cleanTrack}:{cleanLayout}";
    }
}
