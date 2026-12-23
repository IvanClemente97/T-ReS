using TReS.TrackData;
using Xunit;

namespace TReS.Domain.Tests;

public sealed class MapViewportTransformTests
{
    [Fact]
    public void Wide_circuit_in_tall_panel_keeps_its_proportions()
    {
        // Albert Park-like bounds: twice as wide as tall, drawn in a tall
        // panel. Independent axis scaling would stretch it vertically to
        // fill the panel; the uniform scale must not.
        Assert.True(MapViewportTransform.TryCreate(
            minX: 0, maxX: 2000, minY: 0, maxY: 1000,
            viewportWidth: 400, viewportHeight: 800, margin: 30,
            out var transform));

        var origin = transform.ToViewport(new TrackCoordinate(0, 0));
        var farX = transform.ToViewport(new TrackCoordinate(2000, 0));
        var farY = transform.ToViewport(new TrackCoordinate(0, 1000));

        var drawnWidth = farX.X - origin.X;
        var drawnHeight = origin.Y - farY.Y;
        Assert.Equal(2.0, drawnWidth / drawnHeight, precision: 10);
        // Centred vertically with empty space above and below.
        Assert.True(farY.Y > 30);
        Assert.True(origin.Y < 800 - 30);
    }

    [Fact]
    public void Tall_circuit_in_wide_panel_keeps_its_proportions()
    {
        Assert.True(MapViewportTransform.TryCreate(
            minX: -500, maxX: 500, minY: -1000, maxY: 1000,
            viewportWidth: 1000, viewportHeight: 400, margin: 30,
            out var transform));

        var origin = transform.ToViewport(new TrackCoordinate(-500, -1000));
        var farX = transform.ToViewport(new TrackCoordinate(500, -1000));
        var farY = transform.ToViewport(new TrackCoordinate(-500, 1000));
        Assert.Equal(0.5, (farX.X - origin.X) / (origin.Y - farY.Y), precision: 10);
    }

    [Fact]
    public void Catalunya_like_bounds_same_aspect_in_minimap_and_mapa()
    {
        // Synthetic Catalunya-like bounds (elongated, offset from the
        // world origin) in Ivan's two panels: engineer mini-map
        // ~370x470 and MAPA ~610x930. Same uniform scale rule, so the
        // drawn aspect ratio must be identical in both; a per-axis
        // stretch or swapped width/height would deform one of them.
        foreach (var (width, height, margin) in new[] { (370d, 470d, 14d), (610d, 930d, 30d) })
        {
            Assert.True(MapViewportTransform.TryCreate(
                minX: 800, maxX: 2600, minY: 900, maxY: 2100,
                viewportWidth: width, viewportHeight: height, margin: margin,
                out var transform));
            var origin = transform.ToViewport(new TrackCoordinate(800, 900));
            var farX = transform.ToViewport(new TrackCoordinate(2600, 900));
            var farY = transform.ToViewport(new TrackCoordinate(800, 2100));
            Assert.Equal(1800d / 1200d, (farX.X - origin.X) / (origin.Y - farY.Y), precision: 10);
            Assert.InRange(origin.X, margin - 0.001, width - margin);
            Assert.InRange(farX.X, margin, width - margin + 0.001);
            Assert.InRange(farY.Y, margin - 0.001, height - margin);
            Assert.InRange(origin.Y, margin, height - margin + 0.001);
        }
    }

    [Fact]
    public void Origin_stack_is_not_plausible_on_offset_circuit()
    {
        // Paused/menu telemetry reporting every car at (0,0) on a
        // circuit whose bounds sit away from the origin must not be
        // drawn exact (corner stack); pit-lane coordinates near the
        // centerline stay plausible.
        var centerline = new[]
        {
            new TrackCoordinate(800, 900), new TrackCoordinate(2600, 900),
            new TrackCoordinate(2600, 2100), new TrackCoordinate(800, 2100)
        };
        Assert.False(TrackMapProjection.IsPlausibleOnTrack(
            centerline, new TrackCoordinate(0, 0)));
        Assert.True(TrackMapProjection.IsPlausibleOnTrack(
            centerline, new TrackCoordinate(1700, 1500)));
        Assert.True(TrackMapProjection.IsPlausibleOnTrack(
            centerline, new TrackCoordinate(2750, 1500))); // pit lane margin
        Assert.False(TrackMapProjection.IsPlausibleOnTrack(
            centerline, new TrackCoordinate(5000, 5000)));
    }
}
