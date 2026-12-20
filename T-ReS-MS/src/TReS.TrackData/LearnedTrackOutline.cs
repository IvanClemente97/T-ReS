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

    /// <summary>
    /// Dense sampling of the real driven trajectory, with no smoothing or
    /// simplification afterwards: the outline is the path the car actually
    /// drove, at the game's own coordinate scale. Persisted in learned files
    /// as sampleDistanceMeters so a future sampling change is detectable.
    /// </summary>
    public const double SampleDistanceMeters = 1.5;

    private const double MinimumSampleDistanceMeters = SampleDistanceMeters;
    private const double MaximumSegmentJumpMeters = 250;
    private const double MinimumPathLengthMeters = 800;
    private const int MinimumPoints = 40;

    private readonly List<TrackCoordinate> _points = new();

    // Lap progress of each sampled point, parallel to _points (null when the
    // simulator gave none at sampling time). On closing, the outline is
    // rotated so it starts at the point closest to progress 0: that is what
    // makes arc-length projection over the learned outline agree with the
    // game's real lap progress (and lets reference-image calibration points
    // be pinned by lap fraction).
    private readonly List<double?> _pointProgress = new();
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
            ResetFor(identity, participantId, completedLaps);
        }
        else if (!string.IsNullOrWhiteSpace(participantId) &&
                 !string.IsNullOrWhiteSpace(_participantId) &&
                 !string.Equals(_participantId, participantId, StringComparison.OrdinalIgnoreCase) &&
                 !_closed)
        {
            // The reference car changed mid-learning: its trajectory is a
            // different segment of the same circuit, so restart sampling
            // rather than stitching two cars into a false outline.
            ResetFor(identity, participantId, completedLaps);
        }

        var justClosed = false;
        if (!_closed)
        {
            double? validProgress = lapProgress is double candidate &&
                double.IsFinite(candidate) && candidate is >= 0 and <= 1
                ? candidate
                : null;

            if (validProgress is double progress)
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
                _pointProgress.Add(validProgress);
            }
            else
            {
                var distance = Distance(_points[^1], point);
                if (distance > MaximumSegmentJumpMeters)
                {
                    // Teleport/flashback/pit reset: do not draw a chord across
                    // the circuit. Keep coverage, restart the polyline here.
                    _points.Clear();
                    _pointProgress.Clear();
                    _points.Add(point);
                    _pointProgress.Add(validProgress);
                    _pathLengthMeters = 0;
                }
                else if (distance >= MinimumSampleDistanceMeters)
                {
                    _points.Add(point);
                    _pointProgress.Add(validProgress);
                    _pathLengthMeters += distance;
                }
            }

            if (IsLoopComplete(point))
            {
                RotateToStartFinish();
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

    /// <summary>
    /// Forgets everything learned so far, including circuit identity and a
    /// closed outline, so the next observation starts learning from scratch.
    /// This backs the UI's "relearn" action; changing circuit identity also
    /// resets implicitly, but an explicit reset is how the user forces a
    /// re-learn of the same circuit (for example an outline recorded by an
    /// older version).
    /// </summary>
    public void Reset()
    {
        _identity = null;
        _participantId = null;
        _points.Clear();
        _pointProgress.Clear();
        Array.Clear(_coveredBins);
        _pathLengthMeters = 0;
        _lastProgress = null;
        _initialCompletedLaps = null;
        _crossedStartFinish = false;
        _sawProgress = false;
        _closed = false;
    }

    /// <summary>
    /// Rotates the sampled points so the first one is the closest to lap
    /// progress 0 (start/finish), when progress was recorded per point.
    /// Without this the outline would start wherever recording happened to
    /// begin and projecting a lap fraction along it would be offset by that
    /// much. Circular distance is used: a point at 0.999 is as close to the
    /// line as one at 0.001. Ties prefer the smaller progress (just past the
    /// line) so progress 0 sits at or after start/finish.
    /// </summary>
    private void RotateToStartFinish()
    {
        var bestIndex = -1;
        var bestDistance = double.PositiveInfinity;
        var bestProgress = double.PositiveInfinity;
        for (var i = 0; i < _pointProgress.Count; i++)
        {
            if (_pointProgress[i] is not double progress)
                continue;

            var distance = Math.Min(progress, 1 - progress);
            if (distance < bestDistance ||
                (distance == bestDistance && progress < bestProgress))
            {
                bestIndex = i;
                bestDistance = distance;
                bestProgress = progress;
            }
        }

        if (bestIndex <= 0)
            return;

        var points = _points.ToArray();
        var progressValues = _pointProgress.ToArray();
        _points.Clear();
        _pointProgress.Clear();
        for (var i = 0; i < points.Length; i++)
        {
            var source = (bestIndex + i) % points.Length;
            _points.Add(points[source]);
            _pointProgress.Add(progressValues[source]);
        }
    }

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

    private void ResetFor(TrackIdentity identity, string? participantId, int? completedLaps)
    {
        _identity = identity;
        _participantId = participantId;
        _points.Clear();
        _pointProgress.Clear();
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
    /// <summary>
    /// Current learned-outline format/algorithm version, written to every
    /// learned file as learnedVersion. Version 1 (including files with no
    /// learnedVersion at all) predates dense 1.5 m sampling without
    /// smoothing and outlines rotated to start at start/finish, so a stored
    /// outline below this version should be relearned rather than trusted
    /// for lap-progress projection or reference-image calibration. Bump this
    /// whenever sampling or outline semantics change incompatibly.
    /// </summary>
    public const int CurrentLearnedVersion = 2;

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
            IsLearnedOutline = true,
            LearnedVersion = CurrentLearnedVersion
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
            learnedVersion = CurrentLearnedVersion,
            sampleDistanceMeters = TrackOutlineRecorder.SampleDistanceMeters,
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

