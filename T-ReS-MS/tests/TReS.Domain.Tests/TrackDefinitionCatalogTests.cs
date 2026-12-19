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
            Assert.True(catalog.TryGet("acc", "spa", "Spa", "Grand Prix", out var track));
            Assert.True(TrackMapProjection.TryProjectProgress(track!, 0.5, out var coordinate));
            Assert.Equal(50d, coordinate.X);
            Assert.Equal(100d, coordinate.Y);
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
              "centerline": [{ "x": 0, "y": 0 }, { "x": 1, "y": 1 }],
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
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    private static string CreateTempDirectory()
    {
        var path = Path.Combine(Path.GetTempPath(), "TReS-TrackData-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(path);
        return path;
    }
}
