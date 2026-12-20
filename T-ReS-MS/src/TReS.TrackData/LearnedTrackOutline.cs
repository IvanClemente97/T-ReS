using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;

namespace TReS.TrackData;

/// <summary>
/// Identity of the circuit a session is actually running on, as reported by
/// the simulator (never assumed). The learned outline is keyed by this
/// identity, so changing circuit or layout can never reuse another track's
/// outline. When the simulator gives no identifier, the identity is unknown
/// and nothing is persisted or applied.
/// </summary>
public sealed record TrackIdentity(
    string SimulatorId,
    string? TrackId,
    string? Layout,
    string? DisplayName)
{
    public bool IsKnown =>
        !string.IsNullOrWhiteSpace(SimulatorId) &&
        (!string.IsNullOrWhiteSpace(TrackId) || !string.IsNullOrWhiteSpace(DisplayName));

    /// <summary>Stable key: simulator + circuit id (or name) + layout.</summary>
    public string Key => string.Join("|",
        SimulatorId.Trim().ToLowerInvariant(),
        (TrackId ?? DisplayName ?? string.Empty).Trim().ToLowerInvariant(),
        (Layout ?? string.Empty).Trim().ToLowerInvariant());

    public string EffectiveTrackId =>
        !string.IsNullOrWhiteSpace(TrackId) ? TrackId.Trim() : (DisplayName ?? string.Empty).Trim();

    public string EffectiveDisplayName =>
        !string.IsNullOrWhiteSpace(DisplayName) ? DisplayName.Trim() : EffectiveTrackId;
}

public sealed record TrackOutlineState(
    TrackIdentity Identity,
    IReadOnlyList<TrackCoordinate> Points,
    double Coverage,
    bool IsClosed,
    bool JustClosed);

/// <summary>
/// Learns a circuit outline from the trajectory of one car (the player when
/// identified) in world/track-plane coordinates. Points are sampled by
/// distance, lap-progress coverage is tracked in bins, and the loop is
/// declared closed only after essentially a full lap has been covered and
/// the start/finish line has been crossed again (progress wrap or a
/// completed-lap increment). Changing circuit identity resets learning.
/// </summary>
public sealed class TrackOutlineRecorder
{
    private const int CoverageBins = 72;
    // Dense sampling of the real driven trajectory, with no smoothing or
        // simplification afterwards: the outline is the path the car actually
        // drove, at the game's own coordinate scale.
        private const double MinimumSampleDistanceMeters = 1.5;
    private const double MaximumSegmentJumpMeters = 250;
    private const double MinimumPathLengthMeters = 800;
    private const int MinimumPoints = 40;

    private readonly List<TrackCoordinate> _points = new();
    private readonly bool[] _coveredBins = new bool[CoverageBins];
    private TrackIdentity? _identity;
    private string? _participantId;
    private double _pathLengthMeters;
    private double? _lastProgress;
    private int? _initialCompletedLaps;
    private bool _crossedStartFinish;
    private bool _sawProgress;
    private bool _closed;

    public TrackOutlineState? Observe(
        TrackIdentity identity,
        string? participantId,
        TrackCoordinate point,
        double? lapProgress,
        int? completedLaps)
    {
        ArgumentNullException.ThrowIfNull(identity);
        if (!identity.IsKnown ||
            !double.IsFinite(point.X) || !double.IsFinite(point.Y) ||
            Math.Abs(point.X) > 100000 || Math.Abs(point.Y) > 100000)
            return null;

        if (_identity is null || _identity.Key != identity.Key)
        {
            Reset(identity, participantId, completedLaps);
        }
        else if (!string.IsNullOrWhiteSpace(participantId) &&
                 !string.IsNullOrWhiteSpace(_participantId) &&
                 !string.Equals(_participantId, participantId, StringComparison.OrdinalIgnoreCase) &&
                 !_closed)
        {
            // The reference car changed mid-learning: its trajectory is a
            // different segment of the same circuit, so restart sampling
            // rather than stitching two cars into a false outline.
            Reset(identity, participantId, completedLaps);
        }

        var justClosed = false;
        if (!_closed)
        {
            if (lapProgress is double progress && double.IsFinite(progress) && progress is >= 0 and <= 1)
            {
                _sawProgress = true;
                _coveredBins[Math.Min(CoverageBins - 1, (int)(progress * CoverageBins))] = true;
                if (_lastProgress is double previous && previous > 0.9 && progress < 0.1)
                    _crossedStartFinish = true;
                _lastProgress = progress;
            }

            if (completedLaps is int laps)
            {
                _initialCompletedLaps ??= laps;
                if (laps > _initialCompletedLaps.Value)
                    _crossedStartFinish = true;
            }

            if (_points.Count == 0)
            {
                _points.Add(point);
            }
            else
            {
                var distance = Distance(_points[^1], point);
                if (distance > MaximumSegmentJumpMeters)
                {
                    // Teleport/flashback/pit reset: do not draw a chord across
                    // the circuit. Keep coverage, restart the polyline here.
                    _points.Clear();
                    _points.Add(point);
                    _pathLengthMeters = 0;
                }
                else if (distance >= MinimumSampleDistanceMeters)
                {
                    _points.Add(point);
                    _pathLengthMeters += distance;
                }
            }

            if (IsLoopComplete(point))
            {
                _closed = true;
                justClosed = true;
            }
        }

        return new TrackOutlineState(
            _identity!,
            _points.ToArray(),
            Coverage,
            _closed,
            justClosed);
    }

    public double Coverage => _coveredBins.Count(covered => covered) / (double)CoverageBins;

    private bool IsLoopComplete(TrackCoordinate currentPoint)
    {
        if (_points.Count < MinimumPoints || _pathLengthMeters < MinimumPathLengthMeters)
            return false;

        if (_sawProgress)
            return _crossedStartFinish && Coverage >= 0.97;

        // Without lap progress (e.g. EVO shared memory), require a completed
        // lap increment and a return close to where recording started.
        return _crossedStartFinish &&
               _points.Count > 0 &&
               Distance(_points[0], currentPoint) <= 75;
    }

    private void Reset(TrackIdentity identity, string? participantId, int? completedLaps)
    {
        _identity = identity;
        _participantId = participantId;
        _points.Clear();
        Array.Clear(_coveredBins);
        _pathLengthMeters = 0;
        _lastProgress = null;
        _initialCompletedLaps = completedLaps;
        _crossedStartFinish = false;
        _sawProgress = false;
        _closed = false;
    }

    private static double Distance(TrackCoordinate a, TrackCoordinate b)
    {
        var dx = b.X - a.X;
        var dy = b.Y - a.Y;
        return Math.Sqrt((dx * dx) + (dy * dy));
    }
}

/// <summary>
/// Persists a learned outline in the existing track-definition catalog format:
/// the centerline holds world/track-plane coordinates and the calibration is
/// the identity transform, so the next session on the same circuit loads it
/// through <see cref="TrackDefinitionCatalog"/> like any calibrated track.
/// A user-supplied calibrated definition for the same circuit always wins in
/// the UI because learning only runs when the catalog has no match.
/// </summary>
public static class LearnedTrackOutlineStore
{
    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };

    public static TrackDefinition ToDefinition(TrackIdentity identity, IReadOnlyList<TrackCoordinate> points)
    {
        ArgumentNullException.ThrowIfNull(identity);
        ArgumentNullException.ThrowIfNull(points);

        var calibration = new TrackMapCalibration(
            identity.SimulatorId,
            identity.EffectiveTrackId,
            identity.Layout,
            new[]
            {
                new WorldMapAnchor(0, 0, 0, new TrackCoordinate(0, 0)),
                new WorldMapAnchor(1000, 0, 0, new TrackCoordinate(1000, 0)),
                new WorldMapAnchor(0, 0, 1000, new TrackCoordinate(0, 1000))
            });

        return new TrackDefinition(
            identity.SimulatorId,
            identity.EffectiveTrackId,
            identity.EffectiveDisplayName,
            identity.Layout,
            points.ToArray())
        {
            Calibration = calibration,
            IsLearnedOutline = true
        };
    }

    public static string FileNameFor(TrackIdentity identity)
    {
        ArgumentNullException.ThrowIfNull(identity);
        var layout = string.IsNullOrWhiteSpace(identity.Layout) ? string.Empty : $"-{identity.Layout}";
        return $"learned-{Sanitize(identity.SimulatorId)}-{Sanitize(identity.EffectiveTrackId)}{Sanitize(layout)}.json";
    }

    /// <summary>Writes the outline atomically; returns the file path written.</summary>
    public static string Save(string directoryPath, TrackIdentity identity, IReadOnlyList<TrackCoordinate> points)
    {
        ArgumentNullException.ThrowIfNull(identity);
        ArgumentNullException.ThrowIfNull(points);
        if (!identity.IsKnown)
            throw new ArgumentException("Cannot persist an outline for an unknown circuit.", nameof(identity));
        if (points.Count < 3)
            throw new ArgumentException("A learned outline needs at least three points.", nameof(points));

        Directory.CreateDirectory(directoryPath);
        var path = Path.Combine(directoryPath, FileNameFor(identity));
        var document = new
        {
            simulatorId = identity.SimulatorId,
            trackId = identity.EffectiveTrackId,
            displayName = identity.EffectiveDisplayName,
            layout = identity.Layout,
            learned = true,
            centerline = points.Select(point => new { x = point.X, y = point.Y }).ToArray(),
            calibration = new
            {
                simulatorId = identity.SimulatorId,
                trackId = identity.EffectiveTrackId,
                layout = identity.Layout,
                anchors = new[]
                {
                    new { worldX = 0d, worldY = 0d, worldZ = 0d, mapCoordinate = new { x = 0d, y = 0d } },
                    new { worldX = 1000d, worldY = 0d, worldZ = 0d, mapCoordinate = new { x = 1000d, y = 0d } },
                    new { worldX = 0d, worldY = 0d, worldZ = 1000d, mapCoordinate = new { x = 0d, y = 1000d } }
                },
                horizontalAxisA = "X",
                horizontalAxisB = "Z"
            }
        };

        var json = JsonSerializer.Serialize(document, JsonOptions);
        var temporaryPath = path + ".tmp";
        File.WriteAllText(temporaryPath, json, Encoding.UTF8);
        File.Move(temporaryPath, path, overwrite: true);
        return path;
    }

    private static string Sanitize(string value)
    {
        var builder = new StringBuilder(value.Length);
        foreach (var character in value.Trim())
            builder.Append(char.IsLetterOrDigit(character) || character is '-' or '_' or '.'
                ? character
                : '-');
        var sanitized = builder.ToString().Trim('-', '.');
        return sanitized.Length == 0 ? "unknown" : sanitized;
    }
}

