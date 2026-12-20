using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace TReS.TrackData;

/// <summary>Loads user-supplied track centerlines and optional three-point world/map calibrations.</summary>
public sealed class TrackDefinitionCatalog
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = true,
        Converters = { new JsonStringEnumConverter() }
    };

    private readonly IReadOnlyList<TrackDefinition> _definitions;

    private TrackDefinitionCatalog(IReadOnlyList<TrackDefinition> definitions, IReadOnlyList<string> loadErrors)
    {
        _definitions = definitions;
        LoadErrors = loadErrors;
    }

    public int Count => _definitions.Count;
    public IReadOnlyList<TrackDefinition> Definitions => _definitions;

    /// <summary>
    /// One message per track file that was skipped (invalid, unreadable or duplicated),
    /// so the UI can tell the user why a definition did not load instead of failing silently.
    /// </summary>
    public IReadOnlyList<string> LoadErrors { get; }

    public static TrackDefinitionCatalog Load(string directoryPath)
    {
        if (string.IsNullOrWhiteSpace(directoryPath) || !Directory.Exists(directoryPath))
            return new TrackDefinitionCatalog(Array.Empty<TrackDefinition>(), Array.Empty<string>());

        var definitions = new List<TrackDefinition>();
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

                if (!TryCreateDefinition(document, out var definition, out var error) || definition is null)
                {
                    loadErrors.Add($"{fileName}: {error}");
                    continue;
                }

                if (definitions.Any(existing =>
                    string.Equals(existing.SimulatorId, definition.SimulatorId, StringComparison.OrdinalIgnoreCase) &&
                    string.Equals(existing.TrackId, definition.TrackId, StringComparison.OrdinalIgnoreCase) &&
                    string.Equals(existing.Layout, definition.Layout, StringComparison.OrdinalIgnoreCase)))
                {
                    loadErrors.Add(
                        $"{fileName}: definición duplicada de {definition.SimulatorId}/{definition.TrackId}" +
                        $"{(definition.Layout is null ? string.Empty : $" ({definition.Layout})")}; se conserva la primera.");
                    continue;
                }

                definitions.Add(definition);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or ArgumentException)
            {
                loadErrors.Add($"{fileName}: {ex.Message}");
            }
        }

        return new TrackDefinitionCatalog(definitions, loadErrors);
    }

    public bool TryGet(
        string simulatorId,
        string? trackId,
        string? trackName,
        string? layout,
        out TrackDefinition? definition)
    {
        definition = null;
        if (string.IsNullOrWhiteSpace(simulatorId))
            return false;

        var candidates = _definitions.Where(item =>
            string.Equals(item.SimulatorId, simulatorId, StringComparison.OrdinalIgnoreCase)).ToArray();

        var id = Clean(trackId);
        var name = Clean(trackName);
        var requestedLayout = Clean(layout);

        // Each stage filters by layout as well as by identity, so a track with several
        // layouts resolves to the requested one instead of failing on the first match.
        var match = id is null
            ? null
            : SelectByLayout(
                candidates.Where(item => string.Equals(item.TrackId, id, StringComparison.OrdinalIgnoreCase)),
                requestedLayout);

        if (match is null && id is not null && id.Contains(':'))
        {
            var separator = id.IndexOf(':');
            var baseId = id[..separator];
            match = SelectByLayout(
                candidates.Where(item => string.Equals(item.TrackId, baseId, StringComparison.OrdinalIgnoreCase)),
                requestedLayout);
        }

        if (match is null && name is not null)
        {
            match = SelectByLayout(
                candidates.Where(item => string.Equals(item.DisplayName, name, StringComparison.OrdinalIgnoreCase)),
                requestedLayout);
        }

        if (match is null)
            return false;

        definition = match;
        return true;
    }

    private static TrackDefinition? SelectByLayout(IEnumerable<TrackDefinition> matches, string? requestedLayout)
    {
        // Learned outlines are bound to the exact layout they were driven on:
        // a layout-agnostic learned file must not be applied to a known
        // different layout of the same circuit.
        var list = matches
            .Where(item => !item.IsLearnedOutline ||
                           string.Equals(item.Layout, requestedLayout, StringComparison.OrdinalIgnoreCase))
            .ToArray();
        if (list.Length == 0)
            return null;

        if (requestedLayout is not null)
        {
            // Exact layout first, then a layout-agnostic definition. A definition for a
            // different layout is never returned for a known requested layout.
            return list.FirstOrDefault(item =>
                       string.Equals(item.Layout, requestedLayout, StringComparison.OrdinalIgnoreCase))
                   ?? list.FirstOrDefault(item => item.Layout is null);
        }

        // Layout unknown: prefer a layout-agnostic definition over an arbitrary layout.
        return list.FirstOrDefault(item => item.Layout is null) ?? list[0];
    }

    private static bool TryCreateDefinition(
        TrackDefinitionDocument document,
        out TrackDefinition? definition,
        out string? error)
    {
        definition = null;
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
            document.SimulatorId.Trim(),
            document.TrackId.Trim(),
            document.DisplayName.Trim(),
            layout,
            centerline.ToArray())
        {
            Calibration = document.Calibration,
            IsLearnedOutline = document.Learned
        };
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
    }
}
