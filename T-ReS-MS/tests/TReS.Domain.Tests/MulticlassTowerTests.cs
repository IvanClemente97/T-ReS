using System;
using System.Linq;
using TReS.Domain;
using Xunit;

namespace TReS.Domain.Tests;

/// <summary>
/// Synthetic multiclass tower categorisation (Ivan, AMS2 validation):
/// class chip data, grouping by class with overall + class position,
/// legend order, and honest «no class» when the source exposes none.
/// Synthetic rows only; the real AMS2/LMU session is Ivan's check.
/// </summary>
public sealed class MulticlassTowerTests
{
    private static CarTelemetry Car(
        string name, int overall, string? vehicleClass,
        int? classPosition = null, bool isPlayer = false) =>
        new(
            new DriverIdentity(
                $"id-{name}", name, null, null, null, vehicleClass),
            overall, classPosition, null, null, null, null,
            null, null, null, null)
        { IsPlayer = isPlayer };

    [Fact]
    public void Multiclass_groups_by_class_keeping_overall_and_class_position()
    {
        // Interleaved overall order, as in a real AMS2/LMU multiclass race.
        var cars = new[]
        {
            Car("A", 1, "Hypercar"),
            Car("B", 2, "LMGT3"),
            Car("C", 3, "Hypercar"),
            Car("D", 4, "LMP2"),
            Car("E", 5, "LMGT3", isPlayer: true),
            Car("F", 6, "LMP2")
        };

        var result = MulticlassTower.Categorise(cars);

        Assert.True(result.IsMulticlass);
        Assert.Equal(new[] { "Hypercar", "LMGT3", "LMP2" }, result.Classes);
        Assert.Equal(
            new[] { "A", "C", "B", "E", "D", "F" },
            result.Entries.Select(e => e.Car.Driver.DisplayName).ToArray());
        // Overall position is preserved per row; class position counted.
        Assert.Equal(
            new[] { 1, 3, 2, 5, 4, 6 },
            result.Entries.Select(e => e.Car.OverallPosition!.Value).ToArray());
        Assert.Equal(
            new[] { 1, 2, 1, 2, 1, 2 },
            result.Entries.Select(e => e.ClassPosition!.Value).ToArray());
        Assert.Equal(
            new[] { true, false, true, false, true, false },
            result.Entries.Select(e => e.IsFirstOfClass).ToArray());
    }

    [Fact]
    public void Source_class_position_wins_over_counted_one()
    {
        var cars = new[]
        {
            Car("A", 1, "GT3", classPosition: 2),
            Car("B", 2, "GT4", classPosition: 1),
            Car("C", 3, "GT3", classPosition: 1)
        };

        var result = MulticlassTower.Categorise(cars);

        Assert.True(result.IsMulticlass);
        var gt3 = result.Entries.Where(e => e.ClassName == "GT3").ToArray();
        Assert.Equal(new[] { "C", "A" },
            gt3.Select(e => e.Car.Driver.DisplayName).ToArray());
        Assert.Equal(new[] { 1, 2 },
            gt3.Select(e => e.ClassPosition!.Value).ToArray());
    }

    [Fact]
    public void Monoclass_keeps_plain_overall_order_and_no_grouping()
    {
        var cars = new[]
        {
            Car("B", 2, "F1 Modern"),
            Car("A", 1, "F1 Modern"),
            Car("C", 3, "f1 modern")
        };

        var result = MulticlassTower.Categorise(cars);

        Assert.False(result.IsMulticlass);
        Assert.Equal(new[] { "A", "B", "C" },
            result.Entries.Select(e => e.Car.Driver.DisplayName).ToArray());
        Assert.All(result.Entries, e => Assert.False(e.IsFirstOfClass));
    }

    [Fact]
    public void Missing_class_is_never_invented_and_goes_last()
    {
        var cars = new[]
        {
            Car("A", 1, "Hypercar"),
            Car("B", 2, null),
            Car("C", 3, "LMGT3"),
            Car("D", 4, "  unknown ")
        };

        var result = MulticlassTower.Categorise(cars);

        Assert.True(result.IsMulticlass);
        Assert.Equal(new[] { "Hypercar", "LMGT3" }, result.Classes);
        var unknown = result.Entries.Skip(2).ToArray();
        Assert.Equal(new[] { "B", "D" },
            unknown.Select(e => e.Car.Driver.DisplayName).ToArray());
        Assert.All(unknown, e =>
        {
            Assert.Null(e.ClassName);
            Assert.Null(e.ClassPosition);
        });
    }

    [Fact]
    public void No_class_data_at_all_is_not_multiclass()
    {
        var cars = new[] { Car("A", 1, null), Car("B", 2, "") };

        var result = MulticlassTower.Categorise(cars);

        Assert.False(result.IsMulticlass);
        Assert.Empty(result.Classes);
        Assert.All(result.Entries, e => Assert.Null(e.ClassName));
    }

    [Theory]
    [InlineData("  Hypercar ", "Hypercar")]
    [InlineData("GT   3", "GT 3")]
    [InlineData("", null)]
    [InlineData("—", null)]
    [InlineData("Unknown", null)]
    public void Normalize_class_trims_and_drops_placeholders(
        string raw, string? expected) =>
        Assert.Equal(expected, MulticlassTower.NormalizeClass(raw));

    [Fact]
    public void Short_label_trims_long_class_names_for_the_chip()
    {
        Assert.Equal("Hypercar", MulticlassTower.ShortLabel("Hypercar"));
        Assert.Equal("Prototype…",
            MulticlassTower.ShortLabel("Prototype Challenge"));
    }
}
