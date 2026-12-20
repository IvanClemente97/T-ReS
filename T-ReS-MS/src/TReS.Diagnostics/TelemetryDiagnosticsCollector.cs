using System;
using System.Collections.Generic;
using System.Linq;
using TReS.Domain;
using TReS.Telemetry;

namespace TReS.Diagnostics;

public sealed class TelemetryDiagnosticsCollector
{
    private readonly TelemetryCoordinator _coordinator;
    private readonly IReadOnlyList<ITelemetryAdapter> _adapters;

    public TelemetryDiagnosticsCollector(
        TelemetryCoordinator coordinator,
        IEnumerable<ITelemetryAdapter> adapters)
    {
        _coordinator = coordinator ?? throw new ArgumentNullException(nameof(coordinator));
        _adapters = adapters?.ToArray() ?? throw new ArgumentNullException(nameof(adapters));
    }

    public IReadOnlyList<AdapterDiagnostics> GetSnapshot()
    {
        var statuses = _coordinator.GetAdapterStatuses()
            .ToDictionary(status => status.SimulatorId, StringComparer.OrdinalIgnoreCase);
        var pollMetrics = _coordinator.GetPollDiagnostics()
            .ToDictionary(metrics => metrics.SimulatorId, StringComparer.OrdinalIgnoreCase);

        return _adapters.Select(adapter =>
        {
            statuses.TryGetValue(adapter.SimulatorId, out var status);
            pollMetrics.TryGetValue(adapter.SimulatorId, out var metrics);
            var isFaulted = status?.State == AdapterConnectionState.Faulted;

            return new AdapterDiagnostics(
                adapter.SimulatorId,
                adapter.PacketsReceived,
                adapter.PacketsRejected,
                metrics?.AveragePollDurationMilliseconds,
                adapter.LastPacketAt,
                isFaulted ? status?.Detail : adapter.LastError)
            {
                DisplayName = adapter.DisplayName,
                State = status?.State ?? adapter.State,
                StatusDetail = adapter.DetailDiagnostics ?? status?.Detail,
                SamplesRead = adapter.SamplesRead,
                SamplesRejected = adapter.SamplesRejected,
                PollCount = metrics?.PollCount ?? 0,
                SnapshotsPublished = metrics?.SnapshotsPublished ?? 0,
                InvalidSnapshots = metrics?.InvalidSnapshots ?? 0,
                LastSampleAt = adapter.LastSampleAt,
                LastSnapshotAt = metrics?.LastSnapshotAt,
                LastAcceptedAt = metrics?.LastAcceptedAt
            };
        }).ToArray();
    }
}
