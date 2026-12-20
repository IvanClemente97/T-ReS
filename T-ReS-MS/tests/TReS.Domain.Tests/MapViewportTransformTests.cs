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
}
