using TReS.Domain;
namespace TReS.Telemetry;
public interface ITelemetryAdapter : IAsyncDisposable
{
 string SimulatorId { get; }
 string DisplayName { get; }
 AdapterConnectionState State { get; }
 string? LastError => null;
 string? DetailDiagnostics => null;
 long PacketsReceived => 0;
 long PacketsRejected => 0;
 long SamplesRead => 0;
 long SamplesRejected => 0;
 DateTimeOffset? LastPacketAt => null;
 DateTimeOffset? LastSampleAt => null;
 Task StartAsync(CancellationToken cancellationToken);
 ValueTask<SessionSnapshot?> ReadLatestAsync(CancellationToken cancellationToken);
 Task StopAsync(CancellationToken cancellationToken);
}
public static class TelemetryFreshness
{
 public static bool IsFresh(DateTimeOffset sourceTimestamp, DateTimeOffset now, TimeSpan maximumAge)
 { var age = now - sourceTimestamp; return age >= TimeSpan.Zero && age <= maximumAge; }
}
