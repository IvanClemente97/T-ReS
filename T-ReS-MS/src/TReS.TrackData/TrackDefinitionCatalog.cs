using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace TReS.TrackData;

/// <summary>
/// Loads user-supplied track centerlines, optional three-point world/map
/// calibrations and optional reference images (official circuit maps the
/// user drops next to the JSON, calibrated against the learned outline).
/// One JSON file may carry a centerline, a referenceImage, or both; each
/// part loads or fails independently so one bad part never hides the other.
/// </summary>
public sealed class TrackDefinitionCatalog
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = true,
        Converters = { new JsonStringEnumConverter() }
    };

    private readonly IReadOnlyList<TrackDefinition> _definitions;
    private readonly IReadOnlyList<TrackReferenceImage> _referenceImages;

    private TrackDefinitionCatalog(
        IReadOnlyList<TrackDefinition> definitions,
        IReadOnlyList<TrackReferenceImage> referenceImages,
        IReadOnlyList<string> loadErrors)
    {
        _definitions = definitions;
        _referenceImages = referenceImages;
        LoadErrors = loadErrors;
    }

    public int Count => _definitions.Count;
    public IReadOnlyList<TrackDefinition> Definitions => _definitions;

    /// <summary>Reference images declared by the loaded files, in file order.</summary>
    public IReadOnlyList<TrackReferenceImage> ReferenceImages => _referenceImages;

    /// <summary>
    /// One message per track file (or part of a file) that was skipped
    /// (invalid, unreadable or duplicated), so the UI can tell the user why
    /// something did not load instead of failing silently.
    /// </summary>
    public IReadOnlyList<string> LoadErrors { get; }

    public static TrackDefinitionCatalog Load(string directoryPath)
    {
        if (string.IsNullOrWhiteSpace(directoryPath) || !Directory.Exists(directoryPath))
        {
            return new TrackDefinitionCatalog(
                Array.Empty<TrackDefinition>(),
                Array.Empty<TrackReferenceImage>(),
                Array.Empty<string>());
        }

        var definitions = new List<TrackDefinition>();
        var referenceImages = new List<TrackReferenceImage>();
        var loadErrors = new List<string>();

        // Sorted so that, when two files define the same track, the one kept is deterministic.
        var paths = Directory.EnumerateFiles(directoryPath, "*.json", SearchOption.AllDirectories)
            .OrderBy(path => path, StringComparer.OrdinalIgnoreCase);

        foreach (var path in paths)
        {
            var fileName = Path.GetFileName(path);
            try
            {
                using var stream = File.OpenRead(path);
                var document = JsonSerializer.Deserialize<TrackDefinitionDocument>(stream, JsonOptions);
                if (document is null)
                {
                    loadErrors.Add($"{fileName}: el archivo está vacío.");
                    continue;
                }

                if (!TryValidateIdentity(document, out var identityError))
                {
                    loadErrors.Add($"{fileName}: {identityError}");
                    continue;
                }

                if (document.Centerline is null && document.ReferenceImage is null)
                {
                    loadErrors.Add($"{fileName}: falta centerline o referenceImage.");
                    continue;
                }

                if (document.Centerline is not null)
                {
                    if (!TryCreateDefinition(document, out var definition, out var error) || definition is null)
                    {
                        loadErrors.Add($"{fileName}: {error}");
                    }
                    else if (definitions.Any(existing =>
                        string.Equals(existing.SimulatorId, definition.SimulatorId, StringComparison.OrdinalIgnoreCase) &&
                        string.Equals(existing.TrackId, definition.TrackId, StringComparison.OrdinalIgnoreCase) &&
                        string.Equals(existing.Layout, definition.Layout, StringComparison.OrdinalIgnoreCase)))
                    {
                        loadErrors.Add(
                            $"{fileName}: definición duplicada de {definition.SimulatorId}/{definition.TrackId}" +
                            $"{(definition.Layout is null ? string.Empty : $" ({definition.Layout})")}; se conserva la primera.");
                    }
                    else
                    {
                        definitions.Add(definition);
                    }
                }

                if (document.ReferenceImage is not null)
                {
                    var directory = Path.GetDirectoryName(Path.GetFullPath(path)) ?? directoryPath;
                    if (!TryCreateReferenceImage(document, directory, out var reference, out var error) ||
                        reference is null)
                    {
                        loadErrors.Add($"{fileName}: {error}");
                    }
                    else if (referenceImages.Any(existing =>
                        string.Equals(existing.SimulatorId, reference.SimulatorId, StringComparison.OrdinalIgnoreCase) &&
                        string.Equals(existing.TrackId, reference.TrackId, StringComparison.OrdinalIgnoreCase) &&
                        string.Equals(existing.Layout, reference.Layout, StringComparison.OrdinalIgnoreCase)))
                    {
                        loadErrors.Add(
                            $"{fileName}: imagen de referencia duplicada de {reference.SimulatorId}/{reference.TrackId}" +
                            $"{(reference.Layout is null ? string.Empty : $" ({reference.Layout})")}; se conserva la primera.");
                    }
                    else
                    {
                        referenceImages.Add(reference);
                    }
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or ArgumentException)
            {
                loadErrors.Add($"{fileName}: {ex.Message}");
            }
        }

        return new TrackDefinitionCatalog(definitions, referenceImages, loadErrors);
    }

    public bool TryGet(
        string simulatorId,
        string? trackId,
        string? trackName,
        string? layout,
        out TrackDefinition? definition)
    {
        definition = MatchByIdentity(
            _definitions, simulatorId, trackId, trackName, layout,
            item => item.SimulatorId, item => item.TrackId, item => item.DisplayName,
            item => item.Layout, item => item.IsLearnedOutline);
        return definition is not null;
    }

    /// <summary>
    /// Finds the reference image for a circuit with the same matching rules
    /// as <see cref="TryGet"/>: by trackId first (including the base id of a
    /// "base:layout" style id), then by display name, so a file that says
    /// displayName "Melbourne" matches even when the simulator reports a
    /// numeric trackId. A reference for a different known layout is never
    /// returned; a layout-agnostic one matches any layout.
    /// </summary>
    public bool TryGetReferenceImage(
        string simulatorId,
        string? trackId,
        string? trackName,
        string? layout,
        out TrackReferenceImage? reference)
    {
        reference = MatchByIdentity(
            _referenceImages, simulatorId, trackId, trackName, layout,
            item => item.SimulatorId, item => item.TrackId, item => item.DisplayName,
            item => item.Layout, _ => false);
        return reference is not null;
    }

    /// <summary>Convenience wrapper over <see cref="ReferenceImageOverlay.TryResolveReferenceOverlay"/>.</summary>
    public bool TryResolveReferenceOverlay(
        TrackReferenceImage reference,
        TrackDefinition? learnedOrCatalogDefinition,
        out ResolvedReferenceOverlay? resolved,
        out string? error) =>
        ReferenceImageOverlay.TryResolveReferenceOverlay(
            reference, learnedOrCatalogDefinition, out resolved, out error);

    private static T? MatchByIdentity<T>(
        IReadOnlyList<T> items,
        string simulatorId,
        string? trackId,
        string? trackName,
        string? layout,
        Func<T, string> getSimulatorId,
        Func<T, string> getTrackId,
        Func<T, string> getDisplayName,
        Func<T, string?> getLayout,
        Func<T, bool> isLearnedOutline)
        where T : class
    {
        if (string.IsNullOrWhiteSpace(simulatorId))
            return null;

        var candidates = items.Where(item =>
            string.Equals(getSimulatorId(item), simulatorId, StringComparison.OrdinalIgnoreCase)).ToArray();

        var id = Clean(trackId);
        var name = Clean(trackName);
        var requestedLayout = Clean(layout);

        // Each stage filters by layout as well as by identity, so a track with several
        // layouts resolves to the requested one instead of failing on the first match.
        var match = id is null
            ? null
            : SelectByLayout(
                candidates.Where(item => string.Equals(getTrackId(item), id, StringComparison.OrdinalIgnoreCase)),
                requestedLayout, getLayout, isLearnedOutline);

        if (match is null && id is not null && id.Contains(':'))
        {
            var separator = id.IndexOf(':');
            var baseId = id[..separator];
            match = SelectByLayout(
                candidates.Where(item => string.Equals(getTrackId(item), baseId, StringComparison.OrdinalIgnoreCase)),
                requestedLayout, getLayout, isLearnedOutline);
        }

        if (match is null && name is not null)
        {
            match = SelectByLayout(
                candidates.Where(item => string.Equals(getDisplayName(item), name, StringComparison.OrdinalIgnoreCase)),
                requestedLayout, getLayout, isLearnedOutline);
        }

        return match;
    }

    private static T? SelectByLayout<T>(
        IEnumerable<T> matches,
        string? requestedLayout,
        Func<T, string?> getLayout,
        Func<T, bool> isLearnedOutline)
        where T : class
    {
        // Learned outlines are bound to the exact layout they were driven on:
        // a layout-agnostic learned file must not be applied to a known
        // different layout of the same circuit.
        var list = matches
            .Where(item => !isLearnedOutline(item) ||
                           string.Equals(getLayout(item), requestedLayout, StringComparison.OrdinalIgnoreCase))
            .ToArray();
        if (list.Length == 0)
            return null;

        if (requestedLayout is not null)
        {
            // Exact layout first, then a layout-agnostic definition. A definition for a
            // different layout is never returned for a known requested layout.
            return list.FirstOrDefault(item =>
                       string.Equals(getLayout(item), requestedLayout, StringComparison.OrdinalIgnoreCase))
                   ?? list.FirstOrDefault(item => getLayout(item) is null);
        }

        // Layout unknown: prefer a layout-agnostic definition over an arbitrary layout.
        return list.FirstOrDefault(item => getLayout(item) is null) ?? list[0];
    }

    private static bool TryValidateIdentity(TrackDefinitionDocument document, out string? error)
    {
        error = null;

        if (string.IsNullOrWhiteSpace(document.SimulatorId))
        {
            error = "falta simulatorId.";
            return false;
        }

        if (string.IsNullOrWhiteSpace(document.TrackId))
        {
            error = "falta trackId.";
            return false;
        }

        if (string.IsNullOrWhiteSpace(document.DisplayName))
        {
            error = "falta displayName.";
            return false;
        }

        return true;
    }

    private static bool TryCreateDefinition(
        TrackDefinitionDocument document,
        out TrackDefinition? definition,
        out string? error)
    {
        definition = null;
        error = null;

        if (document.Centerline is null)
        {
            error = "falta centerline.";
            return false;
        }

        var centerline = document.Centerline;
        var pointCount = centerline.Count;
        if (pointCount >= 2 && centerline[^1].Equals(centerline[0]))
            pointCount--;

        if (pointCount < 3)
        {
            error = "centerline necesita al menos tres puntos distintos (es un circuito cerrado).";
            return false;
        }

        if (centerline.Any(point =>
                !double.IsFinite(point.X) || !double.IsFinite(point.Y) ||
                Math.Abs(point.X) > 1_000_000 || Math.Abs(point.Y) > 1_000_000))
        {
            error = "centerline contiene coordenadas no finitas o fuera de rango.";
            return false;
        }

        var layout = Clean(document.Layout);

        if (document.Calibration is not null)
        {
            if (!string.Equals(document.Calibration.SimulatorId, document.SimulatorId, StringComparison.OrdinalIgnoreCase) ||
                !string.Equals(document.Calibration.TrackId, document.TrackId, StringComparison.OrdinalIgnoreCase))
            {
                error = "la calibración no corresponde a este simulatorId/trackId.";
                return false;
            }

            var calibrationLayout = Clean(document.Calibration.Layout);
            if (calibrationLayout is not null && layout is not null &&
                !string.Equals(calibrationLayout, layout, StringComparison.OrdinalIgnoreCase))
            {
                error = "el layout de la calibración no coincide con el de la definición.";
                return false;
            }

            if (!TrackMapTransform.TryCreate(document.Calibration, out _))
            {
                error = "calibración inválida (tres anclas no colineales y finitas).";
                return false;
            }
        }

        definition = new TrackDefinition(
            document.SimulatorId!.Trim(),
            document.TrackId!.Trim(),
            document.DisplayName!.Trim(),
            layout,
            centerline.ToArray())
        {
            Calibration = document.Calibration,
            IsLearnedOutline = document.Learned,
            // Learned files from before versioning have no learnedVersion:
            // they are version 1 and get relearned. A version on a
            // non-learned definition means nothing and loads as 0.
            LearnedVersion = document.Learned
                ? Math.Max(0, document.LearnedVersion ?? 1)
                : 0
        };
        return true;
    }

    private static bool TryCreateReferenceImage(
        TrackDefinitionDocument document,
        string directory,
        out TrackReferenceImage? reference,
        out string? error)
    {
        reference = null;
        error = null;

        var image = document.ReferenceImage!;
        if (string.IsNullOrWhiteSpace(image.File))
        {
            error = "referenceImage.file está vacío.";
            return false;
        }

        var file = image.File.Trim();
        var extension = Path.GetExtension(file);
        if (!string.Equals(extension, ".png", StringComparison.OrdinalIgnoreCase) &&
            !string.Equals(extension, ".jpg", StringComparison.OrdinalIgnoreCase) &&
            !string.Equals(extension, ".jpeg", StringComparison.OrdinalIgnoreCase))
        {
            error = $"referenceImage.file debe ser .png, .jpg o .jpeg (es «{file}»).";
            return false;
        }

        // Relative paths resolve against the JSON's own folder, so the image
        // and its JSON travel together in the tracks folder. The image does
        // not have to exist yet for the declaration to load; the UI reports a
        // missing file when it tries to draw it.
        var imagePath = Path.IsPathRooted(file)
            ? Path.GetFullPath(file)
            : Path.GetFullPath(Path.Combine(directory, file));

        var opacity = image.Opacity is double value && double.IsFinite(value)
            ? Math.Clamp(value, 0d, 1d)
            : 0.85;

        var calibrationPoints = new List<ReferenceCalibrationPoint>();
        if (image.CalibrationPoints is not null)
        {
            foreach (var point in image.CalibrationPoints)
            {
                if (point.ImageX is not double imageX || point.ImageY is not double imageY ||
                    !double.IsFinite(imageX) || !double.IsFinite(imageY))
                {
                    error = "un punto de calibración no tiene imageX/imageY finitos.";
                    return false;
                }

                if (point.WorldX.HasValue != point.WorldY.HasValue)
                {
                    error = "un punto de calibración trae solo uno de worldX/worldY; hacen falta los dos o ninguno.";
                    return false;
                }

                if ((point.WorldX is double worldX && !double.IsFinite(worldX)) ||
                    (point.WorldY is double worldY && !double.IsFinite(worldY)))
                {
                    error = "un punto de calibración trae worldX/worldY no finitos.";
                    return false;
                }

                if (point.LapProgress is double progress &&
                    (!double.IsFinite(progress) || progress < 0 || progress > 1))
                {
                    error = "un punto de calibración trae lapProgress fuera de [0, 1].";
                    return false;
                }

                calibrationPoints.Add(new ReferenceCalibrationPoint(
                    imageX, imageY, point.WorldX, point.WorldY, point.LapProgress));
            }
        }

        var vectorOutline = Array.Empty<TrackCoordinate>();
        if (image.VectorOutline is not null)
        {
            if (image.VectorOutline.Any(point => !double.IsFinite(point.X) || !double.IsFinite(point.Y)))
            {
                error = "vectorOutline contiene coordenadas no finitas.";
                return false;
            }

            vectorOutline = image.VectorOutline.ToArray();
        }

        SimilarityTransform2D? directTransform = null;
        if (image.Transform is not null)
        {
            var transform = image.Transform;
            if (transform.A is not double a || transform.B is not double b ||
                transform.TranslationX is not double translationX ||
                transform.TranslationY is not double translationY)
            {
                error = "referenceImage.transform necesita a, b, translationX y translationY.";
                return false;
            }

            directTransform = new SimilarityTransform2D(
                a, b, translationX, translationY, transform.Mirrored);
            if (!directTransform.IsValid)
            {
                error = "referenceImage.transform no es válida (escala cero o valores no finitos).";
                return false;
            }
        }

        reference = new TrackReferenceImage(
            document.SimulatorId!.Trim(),
            document.TrackId!.Trim(),
            document.DisplayName!.Trim(),
            Clean(document.Layout),
            imagePath,
            opacity,
            calibrationPoints,
            vectorOutline,
            directTransform);
        return true;
    }

    private static string? Clean(string? value) =>
        string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    private sealed class TrackDefinitionDocument
    {
        public string? SimulatorId { get; set; }
        public string? TrackId { get; set; }
        public string? DisplayName { get; set; }
        public string? Layout { get; set; }
        public List<TrackCoordinate>? Centerline { get; set; }
        public TrackMapCalibration? Calibration { get; set; }
        public bool Learned { get; set; }
        public int? LearnedVersion { get; set; }
        public ReferenceImageDocument? ReferenceImage { get; set; }
    }

    private sealed class ReferenceImageDocument
    {
        public string? File { get; set; }
        public double? Opacity { get; set; }
        public List<CalibrationPointDocument>? CalibrationPoints { get; set; }
        public List<TrackCoordinate>? VectorOutline { get; set; }
        public TransformDocument? Transform { get; set; }
    }

    private sealed class CalibrationPointDocument
    {
        public double? ImageX { get; set; }
        public double? ImageY { get; set; }
        public double? WorldX { get; set; }
        public double? WorldY { get; set; }
        public double? LapProgress { get; set; }
    }

    private sealed class TransformDocument
    {
        public double? A { get; set; }
        public double? B { get; set; }
        public double? TranslationX { get; set; }
        public double? TranslationY { get; set; }
        public bool Mirrored { get; set; }
    }
}
