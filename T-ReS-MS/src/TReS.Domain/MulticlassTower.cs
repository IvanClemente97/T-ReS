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

    /// <summary>Chip colour for one class, as plain RGB for any UI.</summary>
    public sealed record ClassColor(byte R, byte G, byte B)
    {
        public string Hex => $"#{R:X2}{G:X2}{B:X2}";
    }

    // Canonical class colours (Ivan, LMU validation 2026-12-22: Hyper
    // and GTE shared the same green and could not be told apart). Every
    // known class gets its own stable, legible colour with dark chip
    // text; no two known classes share one.
    private static readonly ClassColor HypercarColor = new(248, 113, 113); // red
    private static readonly ClassColor Lmp2Color = new(96, 165, 250);      // blue
    private static readonly ClassColor Lmp3Color = new(192, 132, 252);     // purple
    private static readonly ClassColor Lmgt3Color = new(74, 222, 128);     // green
    private static readonly ClassColor Gt3Color = new(251, 146, 60);       // orange
    private static readonly ClassColor Gt4Color = new(250, 204, 21);       // amber/yellow

    // Extra colours for classes without a canonical one, assigned in
    // legend order skipping any colour already used in the session.
    private static readonly ClassColor[] FallbackPalette =
    {
        new(45, 212, 255),   // cyan
        new(244, 114, 182),  // pink
        new(45, 212, 191),   // teal
        new(163, 230, 53),   // lime
        new(129, 140, 248),  // indigo
        new(252, 211, 77),   // pale amber
        new(94, 234, 212),   // mint
        new(249, 168, 212),  // pale pink
        new(147, 197, 253),  // pale blue
        new(253, 186, 116),  // pale orange
        new(196, 181, 253),  // lavender
        new(134, 239, 172)   // pale green
    };

    /// <summary>
    /// Canonical colour for a well-known class, or null when the class
    /// has none. LMGT3 is checked before GT3 so it never falls into the
    /// GT3 orange; "Hyper" (LMU) and "Hypercar"/LMH are the same red.
    /// </summary>
    public static ClassColor? KnownClassColor(string? className)
    {
        var key = ClassKey(className);
        if (key.Length == 0)
            return null;
        if (key.Contains("HYPER") || key.Contains("LMH"))
            return HypercarColor;
        if (key.Contains("LMP2"))
            return Lmp2Color;
        if (key.Contains("LMP3"))
            return Lmp3Color;
        if (key.Contains("LMGT3") || key.Contains("GTE"))
            return Lmgt3Color;
        if (key.Contains("GT3"))
            return Gt3Color;
        if (key.Contains("GT4"))
            return Gt4Color;
        return null;
    }

    /// <summary>
    /// Assigns one distinct colour per distinct class in the session
    /// (legend order). Known classes keep their canonical colour;
    /// unknown classes — and a second alias of an already coloured
    /// class, e.g. LMGT3 next to GTE — take the next unused fallback
    /// colour, so no two classes on screen ever share a colour. The
    /// assignment is stable for a stable legend order.
    /// </summary>
    public static IReadOnlyDictionary<string, ClassColor> AssignClassColors(
        IReadOnlyList<string> classes)
    {
        var assigned = new Dictionary<string, ClassColor>(
            StringComparer.OrdinalIgnoreCase);
        var used = new HashSet<ClassColor>();
        var pending = new List<string>();

        foreach (var raw in classes)
        {
            var name = NormalizeClass(raw);
            if (name is null || assigned.ContainsKey(name) ||
                pending.Contains(name, StringComparer.OrdinalIgnoreCase))
                continue;
            var known = KnownClassColor(name);
            if (known is not null && used.Add(known))
                assigned[name] = known;
            else
                pending.Add(name);
        }

        var fallbackIndex = 0;
        foreach (var name in pending)
        {
            ClassColor color;
            do
            {
                color = fallbackIndex < FallbackPalette.Length
                    ? FallbackPalette[fallbackIndex]
                    : GeneratedColor(fallbackIndex - FallbackPalette.Length);
                fallbackIndex++;
            }
            while (!used.Add(color));
            assigned[name] = color;
        }

        return assigned;
    }

    private static string ClassKey(string? className)
    {
        var name = NormalizeClass(className);
        if (name is null)
            return string.Empty;
        return new string(name
            .Where(char.IsLetterOrDigit)
            .Select(char.ToUpperInvariant)
            .ToArray());
    }

    // Golden-angle hues for the (unlikely) case of more classes than
    // the fallback palette: still one distinct colour per class.
    private static ClassColor GeneratedColor(int index)
    {
        var hue = (index * 137.508) % 360.0;
        const double saturation = 0.75;
        const double lightness = 0.65;
        var chroma = (1 - Math.Abs(2 * lightness - 1)) * saturation;
        var x = chroma * (1 - Math.Abs(hue / 60.0 % 2 - 1));
        var m = lightness - chroma / 2;
        var (r, g, b) = hue switch
        {
            < 60 => (chroma, x, 0.0),
            < 120 => (x, chroma, 0.0),
            < 180 => (0.0, chroma, x),
            < 240 => (0.0, x, chroma),
            < 300 => (x, 0.0, chroma),
            _ => (chroma, 0.0, x)
        };
        return new ClassColor(
            (byte)Math.Round((r + m) * 255),
            (byte)Math.Round((g + m) * 255),
            (byte)Math.Round((b + m) * 255));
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
