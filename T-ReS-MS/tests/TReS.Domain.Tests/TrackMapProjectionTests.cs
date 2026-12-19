using TReS.TrackData;
using Xunit;

namespace TReS.Domain.Tests;

public sealed class TrackMapProjectionTests
{
    [Fact]
    public void Progress_zero_and_one_return_centerline_endpoints()
    {
        var track = new TrackDefinition("acc", "spa", "Spa", "GP",
            new[] { new TrackCoordinate(0, 0), new TrackCoordinate(10, 0), new TrackCoordinate(10, 10) });

        Assert.True(TrackMapProjection.TryProjectProgress(track, 0, out var start));
        Assert.Equal(new TrackCoordinate(0, 0), start);
        Assert.True(TrackMapProjection.TryProjectProgress(track, 1, out var end));
        Assert.Equal(new TrackCoordinate(10, 10), end);
    }

    [Fact]
    public void Progress_interpolates_between_centerline_points()
    {
        var track = new TrackDefinition("acc", "spa", "Spa", "GP",
            new[] { new TrackCoordinate(0, 0), new TrackCoordinate(10, 0), new TrackCoordinate(10, 10) });

        Assert.True(TrackMapProjection.TryProjectProgress(track, 0.25, out var point));

        Assert.Equal(new TrackCoordinate(5, 0), point);
    }

    [Theory]
    [InlineData(-0.01)]
    [InlineData(1.01)]
    public void Rejects_invalid_progress(double progress)
    {
        var track = new TrackDefinition("acc", "spa", "Spa", "GP",
            new[] { new TrackCoordinate(0, 0), new TrackCoordinate(1, 1) });

        Assert.False(TrackMapProjection.TryProjectProgress(track, progress, out _));
    }

    [Fact]
    public void Rejects_non_finite_progress()
    {
        var track = new TrackDefinition("acc", "spa", "Spa", "GP",
            new[] { new TrackCoordinate(0, 0), new TrackCoordinate(1, 1) });

        Assert.False(TrackMapProjection.TryProjectProgress(track, double.NaN, out _));
        Assert.False(TrackMapProjection.TryProjectProgress(track, double.PositiveInfinity, out _));
    }

    [Fact]
    public void Rejects_centerline_with_fewer_than_two_points()
    {
        var track = new TrackDefinition("acc", "spa", "Spa", "GP",
            new[] { new TrackCoordinate(0, 0) });

        Assert.False(TrackMapProjection.TryProjectProgress(track, 0.5, out _));
    }

    [Fact]
    public void Affine_calibration_maps_world_xz_to_map_coordinates()
    {
        var calibration = new TrackMapCalibration("acc", "spa", "GP", new[]
        {
            new WorldMapAnchor(0, 0, 0, new TrackCoordinate(0, 0)),
            new WorldMapAnchor(1, 0, 0, new TrackCoordinate(2, 0)),
            new WorldMapAnchor(0, 0, 1, new TrackCoordinate(0, 3))
        });

        Assert.True(TrackMapTransform.TryCreate(calibration, out var transform));
        Assert.True(transform!.TryProject(4, 99, 2, out var projected));
        Assert.Equal(new TrackCoordinate(8, 6), projected);
    }

    [Fact]
    public void Calibration_can_use_y_and_z_as_horizontal_axes()
    {
        var calibration = new TrackMapCalibration("sim", "track", null, new[]
        {
            new WorldMapAnchor(0, 0, 0, new TrackCoordinate(0, 0)),
            new WorldMapAnchor(0, 1, 0, new TrackCoordinate(5, 0)),
            new WorldMapAnchor(0, 0, 1, new TrackCoordinate(0, 7))
        }, WorldCoordinateAxis.Y, WorldCoordinateAxis.Z);

        Assert.True(TrackMapTransform.TryCreate(calibration, out var transform));
        Assert.True(transform!.TryProject(100, 2, 3, out var projected));
        Assert.Equal(new TrackCoordinate(10, 21), projected);
    }

    [Fact]
    public void Rejects_collinear_calibration_anchors()
    {
        var calibration = new TrackMapCalibration("acc", "spa", "GP", new[]
        {
            new WorldMapAnchor(0, 0, 0, new TrackCoordinate(0, 0)),
            new WorldMapAnchor(1, 0, 1, new TrackCoordinate(1, 1)),
            new WorldMapAnchor(2, 0, 2, new TrackCoordinate(2, 2))
        });

        Assert.False(TrackMapTransform.TryCreate(calibration, out _));
    }
}
