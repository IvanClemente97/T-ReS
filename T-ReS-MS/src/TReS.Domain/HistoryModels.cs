using System;
using System.Collections.Generic;

namespace TReS.Domain;

/// <summary>
/// One notable session event as reported by the simulator (F1 Event packet,
/// PacketId 3). Code is the raw four-letter code (SSTA, FTLP, SCAR, PENA…);
/// Label/Detail are the Spanish rendering. SessionTimeSeconds is the game's
/// own session clock when known, so history can place the event on the
/// session timeline without inventing a wall-clock mapping.
/// </summary>
public sealed record SessionEventRecord(
    string Code,
    string Label,
    string? Detail,
    double? SessionTimeSeconds,
    int? VehicleIndex,
    int? LapNumber);

/// <summary>One row of the official final classification (F1 PacketId 8).</summary>
public sealed record FinalClassificationEntry(
    int VehicleIndex,
    int Position,
    int NumLaps,
    int GridPosition,
    int Points,
    int PitStops,
    int ResultStatus,
    string ResultLabel,
    TimeSpan? BestLap,
    double? TotalRaceTimeSeconds,
    int PenaltiesTimeSeconds,
    int NumPenalties,
    IReadOnlyList<string> TyreStintCompounds,
    IReadOnlyList<int> TyreStintEndLaps);

/// <summary>One tyre set assigned to a car (F1 Tyre Sets, PacketId 12).</summary>
public sealed record TyreSetSummary(
    int Index,
    string? ActualCompound,
    string? VisualCompound,
    int WearPercent,
    bool Available,
    int LifeSpanLaps,
    int UsableLifeLaps,
    int LapDeltaMilliseconds,
    bool Fitted);

/// <summary>One completed lap of one car, for history recording.</summary>
public sealed record LapRecord(
    int LapNumber,
    TimeSpan LapTime,
    TimeSpan? Sector1,
    TimeSpan? Sector2,
    TimeSpan? Sector3,
    bool Valid,
    string? Compound);
