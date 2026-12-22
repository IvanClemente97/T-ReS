using System;
using System.Collections.Generic;
using System.Linq;

namespace TReS.Domain;

/// <summary>
/// Multiclass categorisation for the timing tower. Pure and simulator
/// agnostic: it only uses the real vehicle class each adapter reports
/// (AMS2 mCarClassNames, LMU/rF2 mVehicleClass, ACC cup category,
/// AC/CSP carClass, F1 formula). When a source exposes no class (EVO
/// today, AC1 shared memory without CSP) the class stays unknown and is
/// shown as «—», never invented from the car model.
/// </summary>
public static class MulticlassTower
{
    /// <summary>One tower row after categorisation.</summary>
    public sealed record Entry(
        CarTelemetry Car,
        string? ClassName,
        int? ClassPosition,
        bool IsFirstOfClass);

    /// <summary>Categorised tower plus the class legend in display order.</summary>
    public sealed record Result(
        IReadOnlyList<Entry> Entries,
        IReadOnlyList<string> Classes,
        bool IsMulticlass);

    /// <summary>
    /// Normalises a reported class label: trims, collapses inner spaces
    /// and drops placeholder values some sources send for "no class".
    /// Returns null when there is no real class datum.
    /// </summary>
    public static string? NormalizeClass(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
            return null;
        var collapsed = string.Join(
            " ",
            raw.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        return collapsed.ToLowerInvariant() switch
        {
            "" or "-" or "—" or "unknown" or "none" or "n/a" or "null" => null,
            _ => collapsed
        };
    }

    /// <summary>
    /// Orders the tower. Monoclass (zero or one distinct real class):
    /// plain overall order, exactly as before. Multiclass: rows are
    /// grouped by class — classes ordered by their leader's overall
    /// position, cars inside a class by class position — while every
    /// row keeps its overall position for display. Class position comes
    /// from the source when reported (ACC); otherwise it is counted
    /// from the overall order inside the class, which is arithmetic on
    /// real positions, not an invented datum. Cars without a class go
    /// last, ungrouped, with no class position.
    /// </summary>
    public static Result Categorise(IReadOnlyList<CarTelemetry> cars)
    {
        var overall = cars
            .OrderBy(car => car.OverallPosition.HasValue ? 0 : 1)
            .ThenBy(car => car.OverallPosition ?? int.MaxValue)
            .ToArray();

        var classes = overall
            .Select(car => NormalizeClass(car.Driver.VehicleClass))
            .Where(name => name is not null)
            .Select(name => name!)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();

        if (classes.Length <= 1)
        {
            return new Result(
                overall.Select(car => new Entry(
                    car,
                    NormalizeClass(car.Driver.VehicleClass),
                    car.ClassPosition,
                    IsFirstOfClass: false)).ToArray(),
                classes,
                IsMulticlass: false);
        }

        // Class display order: by the best overall position in the class
        // (fastest class first in a race), name as stable tie-break.
        var classOrder = classes
            .OrderBy(name => overall
                .Where(car => string.Equals(
                    NormalizeClass(car.Driver.VehicleClass), name,
                    StringComparison.OrdinalIgnoreCase))
                .Min(car => car.OverallPosition ?? int.MaxValue))
            .ThenBy(name => name, StringComparer.OrdinalIgnoreCase)
            .ToArray();
        var classRank = classOrder
            .Select((name, index) => (name, index))
            .ToDictionary(pair => pair.name, pair => pair.index,
                StringComparer.OrdinalIgnoreCase);

        var counted = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        var entries = new List<Entry>(overall.Length);
        foreach (var car in overall)
        {
            var name = NormalizeClass(car.Driver.VehicleClass);
            int? classPosition = null;
            if (name is not null)
            {
                counted.TryGetValue(name, out var seen);
                counted[name] = seen + 1;
                classPosition = car.ClassPosition is > 0
                    ? car.ClassPosition
                    : seen + 1;
            }

            entries.Add(new Entry(car, name, classPosition, IsFirstOfClass: false));
        }

        var grouped = entries
            .OrderBy(entry => entry.ClassName is null
                ? int.MaxValue
                : classRank[entry.ClassName])
            .ThenBy(entry => entry.ClassPosition ?? int.MaxValue)
            .ThenBy(entry => entry.Car.OverallPosition ?? int.MaxValue)
            .ToArray();

        var seenClasses = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        for (var i = 0; i < grouped.Length; i++)
        {
            var entry = grouped[i];
            if (entry.ClassName is not null && seenClasses.Add(entry.ClassName))
                grouped[i] = entry with { IsFirstOfClass = true };
        }

        return new Result(grouped, classOrder, IsMulticlass: true);
    }

    /// <summary>
    /// Short chip label for a class, e.g. "Hypercar" stays, long names
    /// are trimmed to fit the tower column. The full name stays in the
    /// legend, so trimming never loses the real datum.
    /// </summary>
    public static string ShortLabel(string className)
    {
        var name = NormalizeClass(className) ?? "—";
        if (name.Length <= 12)
            return name;

        // Keep the chip within the same 12-character budget, but do not
        // cut the next word in half when a word boundary fits: e.g.
        // "Prototype Challenge" becomes "Prototype…", not "Prototype C…".
        var prefix = name[..11];
        var lastSpace = prefix.LastIndexOf(' ');
        if (lastSpace >= 4)
            prefix = prefix[..lastSpace];
        return prefix.TrimEnd() + "…";
    }
}
