namespace TReS.Telemetry;

public sealed record AdapterPollDiagnostics(
    string SimulatorId,
    long PollCount,
    long SnapshotsPublished,
    long InvalidSnapshots,
    double? AveragePollDurationMilliseconds,
    DateTimeOffset? LastPollAt,
    DateTimeOffset? LastSnapshotAt,
    DateTimeOffset? LastAcceptedAt);
