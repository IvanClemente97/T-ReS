namespace TReS.Diagnostics;
public sealed record AdapterDiagnostics(string SimulatorId, long PacketsReceived, long PacketsRejected, double? AverageLatencyMilliseconds, DateTimeOffset? LastPacketAt, string? LastError);
