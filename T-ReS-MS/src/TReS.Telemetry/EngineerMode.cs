using System;
using System.Collections.Generic;
using System.Linq;
using TReS.Domain;

namespace TReS.Telemetry;

/// <summary>
/// Which engineer layout the TIMING tab shows. Selected automatically from
/// the session phase: Ivan never changes tab or layout by hand, and when
/// the session moves from qualifying to race the layout follows on its own.
/// </summary>
public enum EngineerLayout
{
    Qualifying,
    Race,
    Practice,
    Neutral
}

public static class EngineerLayoutSelector
{
    public static EngineerLayout Select(SessionPhase phase) => phase switch
    {
        SessionPhase.Qualifying => EngineerLayout.Qualifying,
        SessionPhase.Race => EngineerLayout.Race,
        SessionPhase.Practice or SessionPhase.Warmup or SessionPhase.Hotlap => EngineerLayout.Practice,
        _ => EngineerLayout.Neutral
    };
}

/// <summary>One sector of the player's session, analysed against the field.</summary>
public sealed record SectorAnalysis(
    int Sector,
    TimeSpan? PlayerBest,
    TimeSpan? AbsoluteBest,
    int? PlayerRank,
    int RankedDrivers,
    TimeSpan? DeltaToAbsoluteBest)
{
    /// <summary>True when this is the player's strongest sector by rank, then delta.</summary>
    public bool IsStrongest { get; init; }

    /// <summary>True when this is the player's weakest sector by rank, then delta.</summary>
    public bool IsWeakest { get; init; }
}

/// <summary>
/// Sector analysis for the whole field, from each car's best sectors of the
/// session (completed laps only). Everything is derived from reported data:
/// a sector with no completed lap anywhere stays null, never estimated.
/// </summary>
public sealed record EngineerSectorReport(
    IReadOnlyList<SectorAnalysis> Sectors,
    TimeSpan? TheoreticalBestLap,
    TimeSpan? PlayerBestLap,
    TimeSpan? SessionBestLap,
    int? EliminationCutPosition)
{
    public SectorAnalysis? WeakestSector =>
        Sectors.FirstOrDefault(sector => sector.IsWeakest);

    public SectorAnalysis? StrongestSector =>
        Sectors.FirstOrDefault(sector => sector.IsStrongest);
}

public static class EngineerSectorAnalyzer
{
    public static EngineerSectorReport Analyze(SessionSnapshot snapshot)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        var player = snapshot.Cars.FirstOrDefault(car => car.IsPlayer);
        var bestSectors = new Func<CarTelemetry, TimeSpan?>[]
        {
            car => car.BestSector1Time,
            car => car.BestSector2Time,
            car => car.BestSector3Time
        };

        var sectors = new List<SectorAnalysis>(3);
        for (var index = 0; index < 3; index++)
        {
            var ranked = snapshot.Cars
                .Select(car => (Car: car, Best: bestSectors[index](car)))
                .Where(item => item.Best is not null)
                .OrderBy(item => item.Best!.Value)
                .ToArray();
            var absoluteBest = ranked.Length > 0 ? ranked[0].Best : null;
            var playerBest = player is null ? null : bestSectors[index](player);
            int? playerRank = null;
            if (player is not null && playerBest is not null)
            {
                for (var rank = 0; rank < ranked.Length; rank++)
                {
                    if (ReferenceEquals(ranked[rank].Car, player) ||
                        (player.ParticipantId is not null &&
                         ranked[rank].Car.ParticipantId == player.ParticipantId))
                    {
                        playerRank = rank + 1;
                        break;
                    }
                }
            }

            sectors.Add(new SectorAnalysis(
                index + 1,
                playerBest,
                absoluteBest,
                playerRank,
                ranked.Length,
                playerBest is not null && absoluteBest is not null
                    ? playerBest.Value - absoluteBest.Value
                    : null));
        }

        // Strongest/weakest only when at least two sectors can be ranked;
        // with a single ranked sector "weakest" would be meaningless.
        var rankable = sectors.Where(sector => sector.PlayerRank is not null).ToArray();
        if (rankable.Length >= 2)
        {
            var strongest = rankable
                .OrderBy(sector => sector.PlayerRank!.Value)
                .ThenBy(sector => sector.DeltaToAbsoluteBest ?? TimeSpan.MaxValue)
                .First();
            var weakest = rankable
                .OrderByDescending(sector => sector.PlayerRank!.Value)
                .ThenByDescending(sector => sector.DeltaToAbsoluteBest ?? TimeSpan.Zero)
                .First();
            for (var index = 0; index < sectors.Count; index++)
            {
                if (sectors[index].Sector == strongest.Sector)
                    sectors[index] = sectors[index] with { IsStrongest = true };
                if (sectors[index].Sector == weakest.Sector && weakest.Sector != strongest.Sector)
                    sectors[index] = sectors[index] with { IsWeakest = true };
            }
        }

        TimeSpan? theoretical = null;
        if (sectors.All(sector => sector.PlayerBest is not null))
        {
            theoretical = sectors[0].PlayerBest!.Value +
                          sectors[1].PlayerBest!.Value +
                          sectors[2].PlayerBest!.Value;
        }

        var sessionBest = snapshot.Cars
            .Where(car => car.BestLap is not null)
            .Select(car => car.BestLap!.Value)
            .DefaultIfEmpty()
            .Min();
        return new EngineerSectorReport(
            sectors,
            theoretical,
            player?.BestLap,
            sessionBest == default ? null : sessionBest,
            EliminationCutPosition(snapshot));
    }

    /// <summary>
    /// Elimination cut for Q1/Q2. Only the classic 20-car format is known
    /// for certain (Q1 keeps 15, Q2 keeps 10); any other field size or
    /// session detail returns null instead of inventing a cut line.
    /// </summary>
    public static int? EliminationCutPosition(SessionSnapshot snapshot)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        if (snapshot.Phase != SessionPhase.Qualifying || snapshot.Cars.Count != 20)
            return null;
        return snapshot.SessionDetail switch
        {
            "Q1" => 15,
            "Q2" => 10,
            _ => null
        };
    }

    /// <summary>
    /// Tower sector colour semantics: purple = best of the session,
    /// green = the driver's own best is also shown green in the mockup for
    /// personal-best sectors; here green means within the top group is NOT
    /// assumed. The UI colours purple for absolute best, green for the
    /// player's best sectors, yellow otherwise, grey when unknown.
    /// </summary>
    public static SectorColour ColourFor(
        CarTelemetry car, int sector, EngineerSectorReport report)
    {
        ArgumentNullException.ThrowIfNull(car);
        var best = sector switch
        {
            1 => car.BestSector1Time,
            2 => car.BestSector2Time,
            3 => car.BestSector3Time,
            _ => null
        };
        return ColourForValue(car, sector, best, report);
    }

    /// <summary>
    /// Colour of the sector value actually on screen (tower last sector,
    /// TIMING sector card), F1 pattern: purple = best of the session,
    /// green = personal best, yellow = slower than personal best, grey
    /// when unknown. Purple always wins over green: a personal best that
    /// is also the session best must stay purple, never turn green.
    /// </summary>
    public static SectorColour ColourForValue(
        CarTelemetry car, int sector, TimeSpan? displayed, EngineerSectorReport report)
    {
        ArgumentNullException.ThrowIfNull(car);
        ArgumentNullException.ThrowIfNull(report);
        if (displayed is null || sector is < 1 or > 3)
            return SectorColour.Unknown;
        var absolute = report.Sectors[sector - 1].AbsoluteBest;
        if (absolute is not null && displayed.Value <= absolute.Value + TimeSpan.FromMilliseconds(1))
            return SectorColour.Purple;
        var personalBest = sector switch
        {
            1 => car.BestSector1Time,
            2 => car.BestSector2Time,
            _ => car.BestSector3Time
        };
        if (personalBest is not null &&
            displayed.Value <= personalBest.Value + TimeSpan.FromMilliseconds(1))
            return SectorColour.Green;
        return SectorColour.Yellow;
    }
}

public enum SectorColour
{
    Unknown,
    Purple,
    Green,
    Yellow
}
