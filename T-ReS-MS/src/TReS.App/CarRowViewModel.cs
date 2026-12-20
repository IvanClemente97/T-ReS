namespace TReS.App;

public sealed record CarRowViewModel(
    string Position,
    string ClassPosition,
    string RaceNumber,
    string Driver,
    string Car,
    string Team,
    string Category,
    string Laps,
    string LastLap,
    string BestLap,
    string GapLeader,
    string Interval,
    string Updated);

public sealed record AdapterStatusRowViewModel(
    string DisplayName,
    string State,
    string Traffic,
    string LastSample,
    string Detail);
