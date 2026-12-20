using System;
using TReS.TrackData;
using Xunit;

namespace TReS.Domain.Tests;

public sealed class TrackMapProjectionTests
{
    [Fact]
    public void Progress_zero_and_one_return_the_same_point_on_the_closed_loop()
    {
        var track = new TrackDefinition("acc", "spa", "Spa", "GP",
            new[] { new TrackCoordinate(0, 0), new TrackCoordinate(10, 0), new TrackCoordinate(10, 10) });

        Assert.True(TrackMapProjection.TryProjectProgress(track, 0, out var start));
        Assert.Equal(new TrackCoordinate(0, 0), start);
        Assert.True(TrackMapProjection.TryProjectProgress(track, 1, out var end));
        Assert.Equal(new TrackCoordinate(0, 0), end);
    }

    [Fact]
    public void Progress_interpolates_by_arc_length_not_by_point_index()
    {
        // Long straights and short ends: halfway by point index would be a corner,
        // halfway by arc length is the middle of the second straight.
        var track = new TrackDefinition("acc", "spa", "Spa", "GP",
            new[]
            {
                new TrackCoordinate(0, 0), new TrackCoordinate(100, 0),
                new TrackCoordinate(100, 1), new TrackCoordinate(0, 1)
            });

        Assert.True(TrackMapProjection.TryProjectProgress(track, 0.25, out var point));

        Assert.Equal(50.5, point.X, 6);
        Assert.Equal(0, point.Y, 6);
    }

    [Fact]
    public void Progress_uses_the_closing_segment_back_to_the_start()
    {
        var track = new TrackDefinition("acc", "spa", "Spa", "GP",
            new[]
            {
                new TrackCoordinate(0, 0), new TrackCoordinate(10, 0),
                new TrackCoordinate(10, 10), new TrackCoordinate(0, 10)
            });

        Assert.True(TrackMapProjection.TryProjectProgress(track, 0.875, out var point));

        Assert.Equal(new TrackCoordinate(0, 5), point);
    }

    [Fact]
    public void Repeating_the_first_point_at_the_end_is_the_same_loop()
    {
        var track = new TrackDefinition("acc", "spa", "Spa", "GP",
            new[]
            {
                new TrackCoordinate(0, 0), new TrackCoordinate(10, 0),
                new TrackCoordinate(10, 10), new TrackCoordinate(0, 10),
                new TrackCoordinate(0, 0)
            });

        Assert.True(TrackMapProjection.TryProjectProgress(track, 0.875, out var point));

        Assert.Equal(new TrackCoordinate(0, 5), point);
    }

    [Theory]
    [InlineData(-0.01)]
    [InlineData(1.01)]
    public void Rejects_invalid_progress(double progress)
    {
        var track = new TrackDefinition("acc", "spa", "Spa", "GP",
            new[] { new TrackCoordinate(0, 0), new TrackCoordinate(1, 1), new TrackCoordinate(2, 0) });

        Assert.False(TrackMapProjection.TryProjectProgress(track, progress, out _));
    }

    [Fact]
    public void Rejects_non_finite_progress()
    {
        var track = new TrackDefinition("acc", "spa", "Spa", "GP",
            new[] { new TrackCoordinate(0, 0), new TrackCoordinate(1, 1), new TrackCoordinate(2, 0) });

        Assert.False(TrackMapProjection.TryProjectProgress(track, double.NaN, out _));
        Assert.False(TrackMapProjection.TryProjectProgress(track, double.PositiveInfinity, out _));
    }

    [Fact]
    public void Rejects_centerline_with_fewer_than_three_distinct_points()
    {
        var twoPoints = new TrackDefinition("acc", "spa", "Spa", "GP",
            new[] { new TrackCoordinate(0, 0), new TrackCoordinate(1, 1) });
        var repeatedStart = new TrackDefinition("acc", "spa", "Spa", "GP",
            new[] { new TrackCoordinate(0, 0), new TrackCoordinate(1, 1), new TrackCoordinate(0, 0) });

        Assert.False(TrackMapProjection.TryProjectProgress(twoPoints, 0.5, out _));
        Assert.False(TrackMapProjection.TryProjectProgress(repeatedStart, 0.5, out _));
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
