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

    private TrackDefinitionCatalog(IReadOnlyList<TrackDefinition> definitions) =>
        _definitions = definitions;

    public int Count => _definitions.Count;
    public IReadOnlyList<TrackDefinition> Definitions => _definitions;

    public static TrackDefinitionCatalog Load(string directoryPath)
    {
        if (string.IsNullOrWhiteSpace(directoryPath) || !Directory.Exists(directoryPath))
            return new TrackDefinitionCatalog(Array.Empty<TrackDefinition>());

        var definitions = new List<TrackDefinition>();
        foreach (var path in Directory.EnumerateFiles(directoryPath, "*.json", SearchOption.AllDirectories))
        {
            try
            {
                using var stream = File.OpenRead(path);
                var document = JsonSerializer.Deserialize<TrackDefinitionDocument>(stream, JsonOptions);
                if (document is null || !TryCreateDefinition(document, out var definition) || definition is null)
                    continue;

                if (definitions.Any(existing =>
                    string.Equals(existing.SimulatorId, definition.SimulatorId, StringComparison.OrdinalIgnoreCase) &&
                    string.Equals(existing.TrackId, definition.TrackId, StringComparison.OrdinalIgnoreCase) &&
                    string.Equals(existing.Layout, definition.Layout, StringComparison.OrdinalIgnoreCase)))
                    continue;

                definitions.Add(definition);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or ArgumentException)
            {
                // Invalid user track files are skipped; the remaining catalog remains usable.
            }
        }

        return new TrackDefinitionCatalog(definitions);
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

        var match = id is null
            ? null
            : candidates.FirstOrDefault(item =>
                string.Equals(item.TrackId, id, StringComparison.OrdinalIgnoreCase));

        if (match is null && id is not null && id.Contains(':'))
        {
            var separator = id.IndexOf(':');
            var baseId = id[..separator];
            match = candidates.FirstOrDefault(item =>
                string.Equals(item.TrackId, baseId, StringComparison.OrdinalIgnoreCase));
        }

        if (match is null && name is not null)
        {
            match = candidates.FirstOrDefault(item =>
                string.Equals(item.DisplayName, name, StringComparison.OrdinalIgnoreCase));
        }

        if (match is null)
            return false;

        if (requestedLayout is not null && match.Layout is not null &&
            !string.Equals(match.Layout, requestedLayout, StringComparison.OrdinalIgnoreCase))
            return false;

        definition = match;
        return true;
    }

    private static bool TryCreateDefinition(TrackDefinitionDocument document, out TrackDefinition? definition)
    {
        definition = null;
        if (string.IsNullOrWhiteSpace(document.SimulatorId) ||
            string.IsNullOrWhiteSpace(document.TrackId) ||
            string.IsNullOrWhiteSpace(document.DisplayName) ||
            document.Centerline is null ||
            document.Centerline.Count < 2 ||
            document.Centerline.Any(point =>
                !double.IsFinite(point.X) || !double.IsFinite(point.Y) ||
                Math.Abs(point.X) > 1_000_000 || Math.Abs(point.Y) > 1_000_000))
            return false;

        if (document.Calibration is not null)
        {
            if (!string.Equals(document.Calibration.SimulatorId, document.SimulatorId, StringComparison.OrdinalIgnoreCase) ||
                !string.Equals(document.Calibration.TrackId, document.TrackId, StringComparison.OrdinalIgnoreCase) ||
                !TrackMapTransform.TryCreate(document.Calibration, out _))
                return false;
        }

        definition = new TrackDefinition(
            document.SimulatorId.Trim(),
            document.TrackId.Trim(),
            document.DisplayName.Trim(),
            Clean(document.Layout),
            document.Centerline.ToArray())
        {
            Calibration = document.Calibration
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
    }
}
