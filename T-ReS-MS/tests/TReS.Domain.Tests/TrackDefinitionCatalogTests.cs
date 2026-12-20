using System;
using System.IO;
using TReS.TrackData;
using Xunit;

namespace TReS.Domain.Tests;

public sealed class TrackDefinitionCatalogTests
{
    [Fact]
    public void Loads_track_centerline_and_projects_normalized_progress()
    {
        var directory = CreateTempDirectory();
        try
        {
            File.WriteAllText(Path.Combine(directory, "spa.json"), """
            {
              "simulatorId": "acc",
              "trackId": "spa",
              "displayName": "Circuit de Spa-Francorchamps",
              "layout": "Grand Prix",
              "centerline": [
                { "x": 0, "y": 0 },
                { "x": 50, "y": 100 },
                { "x": 100, "y": 0 }
              ]
            }
            """);

            var catalog = TrackDefinitionCatalog.Load(directory);
            Assert.Equal(1, catalog.Count);
            Assert.Empty(catalog.LoadErrors);
            Assert.True(catalog.TryGet("acc", "spa", "Spa", "Grand Prix", out var track));
            Assert.True(TrackMapProjection.TryProjectProgress(track!, 0.5, out var coordinate));
            // Arc-length interpolation over the closed loop, not the middle point.
            Assert.Equal(72.36, coordinate.X, 2);
            Assert.Equal(55.28, coordinate.Y, 2);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public void Selects_the_requested_layout_when_a_track_has_several()
    {
        var directory = CreateTempDirectory();
        try
        {
            File.WriteAllText(Path.Combine(directory, "a-gp.json"), TrackJson("spa", "Grand Prix"));
            File.WriteAllText(Path.Combine(directory, "b-endurance.json"), TrackJson("spa", "Endurance"));

            var catalog = TrackDefinitionCatalog.Load(directory);

            Assert.Equal(2, catalog.Count);
            Assert.True(catalog.TryGet("acc", "spa", null, "Endurance", out var endurance));
            Assert.Equal("Endurance", endurance!.Layout);
            Assert.True(catalog.TryGet("acc", "spa", null, "Grand Prix", out var grandPrix));
            Assert.Equal("Grand Prix", grandPrix!.Layout);
            Assert.False(catalog.TryGet("acc", "spa", null, "Short", out _));
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public void Reports_files_that_do_not_load_instead_of_skipping_them_silently()
    {
        var directory = CreateTempDirectory();
        try
        {
            File.WriteAllText(Path.Combine(directory, "a-valid.json"), TrackJson("spa", "Grand Prix"));
            File.WriteAllText(Path.Combine(directory, "b-duplicate.json"), TrackJson("spa", "Grand Prix"));
            File.WriteAllText(Path.Combine(directory, "c-broken.json"), "{ not json");
            File.WriteAllText(Path.Combine(directory, "d-incomplete.json"), """
            { "simulatorId": "acc", "trackId": "spa" }
            """);

            var catalog = TrackDefinitionCatalog.Load(directory);

            Assert.Equal(1, catalog.Count);
            Assert.Equal(3, catalog.LoadErrors.Count);
            Assert.Contains(catalog.LoadErrors, error => error.Contains("b-duplicate.json"));
            Assert.Contains(catalog.LoadErrors, error => error.Contains("c-broken.json"));
            Assert.Contains(catalog.LoadErrors, error => error.Contains("d-incomplete.json"));
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public void Rejects_track_definition_with_invalid_calibration()
    {
        var directory = CreateTempDirectory();
        try
        {
            File.WriteAllText(Path.Combine(directory, "bad.json"), """
            {
              "simulatorId": "acc",
              "trackId": "bad",
              "displayName": "Bad Track",
              "centerline": [{ "x": 0, "y": 0 }, { "x": 50, "y": 100 }, { "x": 100, "y": 0 }],
              "calibration": {
                "simulatorId": "acc",
                "trackId": "bad",
                "anchors": [
                  { "worldX": 0, "worldY": 0, "worldZ": 0, "mapCoordinate": { "x": 0, "y": 0 } },
                  { "worldX": 1, "worldY": 0, "worldZ": 1, "mapCoordinate": { "x": 1, "y": 1 } },
                  { "worldX": 2, "worldY": 0, "worldZ": 2, "mapCoordinate": { "x": 2, "y": 2 } }
                ]
              }
            }
            """);

            var catalog = TrackDefinitionCatalog.Load(directory);
            Assert.Equal(0, catalog.Count);
            Assert.Single(catalog.LoadErrors);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    private static string TrackJson(string trackId, string layout) => $$"""
        {
          "simulatorId": "acc",
          "trackId": "{{trackId}}",
          "displayName": "Spa",
          "layout": "{{layout}}",
          "centerline": [
            { "x": 0, "y": 0 },
            { "x": 50, "y": 100 },
            { "x": 100, "y": 0 }
          ]
        }
        """;

    private static string CreateTempDirectory()
    {
        var path = Path.Combine(Path.GetTempPath(), "TReS-TrackData-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(path);
        return path;
    }
}
