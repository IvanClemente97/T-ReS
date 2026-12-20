using TReS.Domain;

namespace TReS.Diagnostics;

public sealed record AdapterDiagnostics(
    string SimulatorId,
    long PacketsReceived,
    long PacketsRejected,
    double? AverageLatencyMilliseconds,
    DateTimeOffset? LastPacketAt,
    string? LastError)
{
    public string DisplayName { get; init; } = SimulatorId;
    public AdapterConnectionState State { get; init; } = AdapterConnectionState.Disconnected;
    public string? StatusDetail { get; init; }
    public long SamplesRead { get; init; }
    public long SamplesRejected { get; init; }
    public long PollCount { get; init; }
    public long SnapshotsPublished { get; init; }
    public long InvalidSnapshots { get; init; }
    public DateTimeOffset? LastSampleAt { get; init; }
    public DateTimeOffset? LastSnapshotAt { get; init; }
    public DateTimeOffset? LastAcceptedAt { get; init; }
}
