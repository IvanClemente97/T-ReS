using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using TReS.Domain;

namespace TReS.Telemetry;

/// <summary>
/// Starts and polls all configured simulator adapters, validates their snapshots and exposes a thread-safe latest view for the UI.
/// Polling and visual rendering are deliberately separate; the WPF dashboard can render at 30 Hz without forcing every source to emit at that rate.
/// </summary>
public sealed class TelemetryCoordinator : IAsyncDisposable
{
    private readonly IReadOnlyList<ITelemetryAdapter> _adapters;
    private readonly TimeSpan _pollInterval;
    private readonly TimeSpan _maximumAge;
    private readonly LatestSnapshotStore _store = new();
    private readonly object _statusLock = new();
    private readonly Dictionary<string, AdapterStatus> _statuses = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, PollMetrics> _pollMetrics = new(StringComparer.OrdinalIgnoreCase);
    private readonly List<Task> _pollTasks = new();
    private CancellationTokenSource? _lifetime;
    private int _started;
    private int _disposed;

    public TelemetryCoordinator(
        IEnumerable<ITelemetryAdapter> adapters,
        TimeSpan? pollInterval = null,
        TimeSpan? maximumAge = null)
    {
        ArgumentNullException.ThrowIfNull(adapters);
        _adapters = adapters.ToArray();
        if (_adapters.Select(adapter => adapter.SimulatorId).Distinct(StringComparer.OrdinalIgnoreCase).Count() != _adapters.Count)
            throw new ArgumentException("Only one adapter per simulator id can be registered.", nameof(adapters));

        _pollInterval = pollInterval ?? TimeSpan.FromMilliseconds(33);
        _maximumAge = maximumAge ?? TimeSpan.FromSeconds(2);
        if (_pollInterval <= TimeSpan.Zero)
            throw new ArgumentOutOfRangeException(nameof(pollInterval));
        if (_maximumAge <= TimeSpan.Zero)
            throw new ArgumentOutOfRangeException(nameof(maximumAge));

        foreach (var adapter in _adapters)
        {
            _statuses[adapter.SimulatorId] = new AdapterStatus(
                adapter.SimulatorId, adapter.DisplayName, AdapterConnectionState.Disconnected, "Not started");
            _pollMetrics[adapter.SimulatorId] = new PollMetrics();
        }
    }

    public TimeSpan PollInterval => _pollInterval;
    public TimeSpan MaximumAge => _maximumAge;

    public async Task StartAsync(CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
        if (Interlocked.CompareExchange(ref _started, 1, 0) != 0)
            return;

        var lifetime = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        _lifetime = lifetime;

        foreach (var adapter in _adapters)
        {
            try
            {
                await adapter.StartAsync(lifetime.Token).ConfigureAwait(false);
                SetStatus(adapter, adapter.State, adapter.LastError ?? "Waiting for telemetry");
                _pollTasks.Add(PollAdapterAsync(adapter, lifetime.Token));
            }
            catch (OperationCanceledException) when (lifetime.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                SetStatus(adapter, AdapterConnectionState.Faulted, ex.Message);
            }
        }
    }

    public IReadOnlyList<SessionSnapshot> GetLatestSnapshots(DateTimeOffset? now = null)
    {
        var currentTime = now ?? DateTimeOffset.UtcNow;
        var snapshots = new List<SessionSnapshot>(_adapters.Count);
        foreach (var adapter in _adapters)
        {
            if (_store.TryGetLatest(adapter.SimulatorId, currentTime, _maximumAge, out var snapshot) &&
                snapshot is not null)
                snapshots.Add(snapshot);
        }

        return snapshots;
    }

    public bool TryGetLatestSnapshot(string simulatorId, out SessionSnapshot? snapshot, DateTimeOffset? now = null) =>
        _store.TryGetLatest(simulatorId, now ?? DateTimeOffset.UtcNow, _maximumAge, out snapshot);

    public IReadOnlyList<AdapterPollDiagnostics> GetPollDiagnostics()
    {
        lock (_statusLock)
            return _adapters.Select(adapter => _pollMetrics[adapter.SimulatorId].ToSnapshot(adapter.SimulatorId)).ToArray();
    }

    public IReadOnlyList<AdapterStatus> GetAdapterStatuses()
    {
        lock (_statusLock)
            return _adapters.Select(adapter => _statuses[adapter.SimulatorId]).ToArray();
    }

    public async Task StopAsync(CancellationToken cancellationToken = default)
    {
        var lifetime = Interlocked.Exchange(ref _lifetime, null);
        lifetime?.Cancel();

        if (_pollTasks.Count > 0)
        {
            try
            {
                await Task.WhenAll(_pollTasks).WaitAsync(cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
            }
            catch (OperationCanceledException)
            {
            }
            _pollTasks.Clear();
        }

        foreach (var adapter in _adapters)
        {
            try
            {
                await adapter.StopAsync(cancellationToken).ConfigureAwait(false);
                SetStatus(adapter, AdapterConnectionState.Disconnected, "Stopped");
            }
            catch (Exception ex)
            {
                RecordPoll(adapter, startedAt, null, null);
                SetStatus(adapter, AdapterConnectionState.Faulted, ex.Message);
            }
        }

        lifetime?.Dispose();
        Interlocked.Exchange(ref _started, 0);
    }

    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
            return;

        await StopAsync(CancellationToken.None).ConfigureAwait(false);
        foreach (var adapter in _adapters)
        {
            try
            {
                await adapter.DisposeAsync().ConfigureAwait(false);
            }
            catch
            {
                // A failed adapter disposal must not prevent the remaining adapters from being released.
            }
        }
    }

    private async Task PollAdapterAsync(ITelemetryAdapter adapter, CancellationToken cancellationToken)
    {
        while (!cancellationToken.IsCancellationRequested)
        {
            var startedAt = Stopwatch.GetTimestamp();
            try
            {
                var snapshot = await adapter.ReadLatestAsync(cancellationToken).ConfigureAwait(false);
                if (snapshot is not null)
                {
                    var result = _store.Publish(snapshot, DateTimeOffset.UtcNow, _maximumAge);
                    RecordPoll(adapter, startedAt, snapshot, result.Status);
                    if (result.Status == SnapshotPublishStatus.Invalid)
                    {
                        SetStatus(adapter, AdapterConnectionState.Faulted,
                            string.Join("; ", result.Issues.Select(issue => issue.Message)));
                    }
                    else
                    {
                        SetStatus(adapter, adapter.State, adapter.LastError);
                    }
                }
                else
                {
                    RecordPoll(adapter, startedAt, null, null);
                    var detail = adapter.LastError ??
                        (adapter.State == AdapterConnectionState.Connected ? "Waiting for telemetry data" : null);
                    SetStatus(adapter, adapter.State, detail);
                }
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                RecordPoll(adapter, startedAt, null, null);
                SetStatus(adapter, AdapterConnectionState.Faulted, ex.Message);
            }

            try
            {
                await Task.Delay(_pollInterval, cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                break;
            }
        }
    }

    private void RecordPoll(
        ITelemetryAdapter adapter,
        long startedAt,
        SessionSnapshot? snapshot,
        SnapshotPublishStatus? publishStatus)
    {
        var duration = Stopwatch.GetElapsedTime(startedAt).TotalMilliseconds;
        lock (_statusLock)
        {
            var metrics = _pollMetrics[adapter.SimulatorId];
            metrics.PollCount++;
            metrics.TotalPollDurationMilliseconds += duration;
            metrics.LastPollAt = DateTimeOffset.UtcNow;
            if (snapshot is not null)
                metrics.LastSnapshotAt = snapshot.SourceTimestamp;
            if (publishStatus == SnapshotPublishStatus.Accepted && snapshot is not null)
            {
                metrics.SnapshotsPublished++;
                metrics.LastAcceptedAt = snapshot.SourceTimestamp;
            }
            else if (publishStatus == SnapshotPublishStatus.Invalid)
            {
                metrics.InvalidSnapshots++;
            }
        }
    }

    private void SetStatus(ITelemetryAdapter adapter, AdapterConnectionState state, string? detail)
    {
        lock (_statusLock)
            _statuses[adapter.SimulatorId] = new AdapterStatus(adapter.SimulatorId, adapter.DisplayName, state, detail);
    }
    private sealed class PollMetrics
    {
        public long PollCount { get; set; }
        public long SnapshotsPublished { get; set; }
        public long InvalidSnapshots { get; set; }
        public double TotalPollDurationMilliseconds { get; set; }
        public DateTimeOffset? LastPollAt { get; set; }
        public DateTimeOffset? LastSnapshotAt { get; set; }
        public DateTimeOffset? LastAcceptedAt { get; set; }

        public AdapterPollDiagnostics ToSnapshot(string simulatorId) => new(
            simulatorId,
            PollCount,
            SnapshotsPublished,
            InvalidSnapshots,
            PollCount == 0 ? null : TotalPollDurationMilliseconds / PollCount,
            LastPollAt,
            LastSnapshotAt,
            LastAcceptedAt);
    }
}
