using System;
using System.IO;
using System.IO.MemoryMappedFiles;
using System.Threading;
using System.Threading.Tasks;
using TReS.Domain;
using TReS.Telemetry;

namespace TReS.Adapters.EVO;

/// <summary>
/// Read-only reader for AC EVO's Local named shared-memory pages.
/// Opponent coordinates/IDs are available; rival names, class, per-car laps and official positions are not exposed by the decoded public fields.
/// </summary>
public sealed class EvoSharedMemoryTelemetryAdapter : ITelemetryAdapter
{
    private const string GraphicsMapName = @"Local\acevo_pmf_graphics";
    private const string StaticMapName = @"Local\acevo_pmf_static";
    private const int GraphicsMapSize = 8192;
    private const int StaticMapSize = 2048;

    private readonly TimeSpan _maximumAge;
    private readonly string? _serverLogPath;
    private readonly TimeSpan _logMaximumAge;
    private MemoryMappedFile? _graphicsMap;
    private MemoryMappedFile? _staticMap;
    private MemoryMappedViewAccessor? _graphicsView;
    private MemoryMappedViewAccessor? _staticView;
    private string? _lastError;
    private long _samplesRead;
    private long _samplesRejected;
    private long _lastSampleTicks;

    public EvoSharedMemoryTelemetryAdapter(TimeSpan? maximumAge = null, string? serverLogPath = null, TimeSpan? logMaximumAge = null)
    {
        _maximumAge = maximumAge ?? TimeSpan.FromSeconds(1);
        _serverLogPath = string.IsNullOrWhiteSpace(serverLogPath) ? null : Path.GetFullPath(serverLogPath);
        _logMaximumAge = logMaximumAge ?? TimeSpan.FromSeconds(45);
        if (_maximumAge <= TimeSpan.Zero)
            throw new ArgumentOutOfRangeException(nameof(maximumAge));
    }

    public string SimulatorId => "assetto_corsa_evo";
    public string DisplayName => "Assetto Corsa EVO";
    public AdapterConnectionState State { get; private set; } = AdapterConnectionState.Disconnected;
    public string? LastError => _lastError;
    public long SamplesRead => Interlocked.Read(ref _samplesRead);
    public long SamplesRejected => Interlocked.Read(ref _samplesRejected);
    public DateTimeOffset? LastSampleAt => ReadTimestamp(ref _lastSampleTicks);

    public Task StartAsync(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        TryOpenMaps();
        return Task.CompletedTask;
    }

    public ValueTask<SessionSnapshot?> ReadLatestAsync(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var now = DateTimeOffset.UtcNow;
        SessionSnapshot? graphicsSnapshot = null;

        if (TryOpenMaps() && _graphicsView is not null && _staticView is not null)
        {
            try
            {
                var graphics = new byte[GraphicsMapSize];
                var staticPage = new byte[StaticMapSize];
                var graphicsBytes = _graphicsView.ReadArray(0, graphics, 0, graphics.Length);
                var staticBytes = _staticView.ReadArray(0, staticPage, 0, staticPage.Length);
                if (graphicsBytes >= EvoSnapshotMapper.GraphicsMinimumSize &&
                    staticBytes >= EvoSnapshotMapper.StaticMinimumSize)
                {
                    if (graphics[3852] > 0 &&
                        !EvoSnapshotMapper.TryCreateSnapshot(graphics, staticPage, now, out graphicsSnapshot))
                    {
                        Interlocked.Increment(ref _samplesRejected);
                        _lastError = "AC EVO graphics shared-memory data failed snapshot validation.";
                    }
                }
                else
                {
                    Interlocked.Increment(ref _samplesRejected);
                    _lastError = "AC EVO shared-memory page is smaller than the supported layout.";
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ObjectDisposedException)
            {
                _lastError = ex.Message;
                CloseMaps();
            }
        }

        EvoServerLogSnapshot? logSnapshot = null;
        if (_serverLogPath is not null)
            EvoServerLogParser.TryReadFile(_serverLogPath, now, _logMaximumAge, out logSnapshot);

        SessionSnapshot? snapshot = graphicsSnapshot is not null && logSnapshot is not null
            ? EvoSnapshotEnricher.Merge(graphicsSnapshot, logSnapshot)
            : graphicsSnapshot ?? (logSnapshot is not null ? EvoSnapshotEnricher.ToSnapshot(logSnapshot) : null);

        if (snapshot is null)
        {
            State = _lastError is null ? AdapterConnectionState.Connecting : State;
            return ValueTask.FromResult<SessionSnapshot?>(null);
        }

        var validation = TelemetrySnapshotValidator.Validate(snapshot, now, _maximumAge);
        if (validation.Count > 0)
        {
            Interlocked.Increment(ref _samplesRejected);
            _lastError = string.Join("; ", validation.Select(issue => issue.Message));
            State = AdapterConnectionState.Faulted;
            return ValueTask.FromResult<SessionSnapshot?>(null);
        }

        _lastError = null;
        Interlocked.Increment(ref _samplesRead);
        Interlocked.Exchange(ref _lastSampleTicks, snapshot.SourceTimestamp.UtcDateTime.Ticks);
        State = AdapterConnectionState.Connected;
        return ValueTask.FromResult<SessionSnapshot?>(snapshot);
    }

    public Task StopAsync(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        CloseMaps();
        State = AdapterConnectionState.Disconnected;
        return Task.CompletedTask;
    }

    public ValueTask DisposeAsync()
    {
        CloseMaps();
        State = AdapterConnectionState.Disconnected;
        return ValueTask.CompletedTask;
    }

    private static DateTimeOffset? ReadTimestamp(ref long ticks)
    {
        var value = Interlocked.Read(ref ticks);
        return value == 0 ? null : new DateTimeOffset(value, TimeSpan.Zero);
    }

    private bool TryOpenMaps()
    {
        if (_graphicsView is not null && _staticView is not null)
            return true;

        if (!OperatingSystem.IsWindows())
        {
            _lastError = "AC EVO shared memory is available only on Windows.";
            State = AdapterConnectionState.Faulted;
            return false;
        }

        try
        {
            _graphicsMap = MemoryMappedFile.OpenExisting(GraphicsMapName, MemoryMappedFileRights.Read);
            _staticMap = MemoryMappedFile.OpenExisting(StaticMapName, MemoryMappedFileRights.Read);
            _graphicsView = _graphicsMap.CreateViewAccessor(0, GraphicsMapSize, MemoryMappedFileAccess.Read);
            _staticView = _staticMap.CreateViewAccessor(0, StaticMapSize, MemoryMappedFileAccess.Read);
            _lastError = null;
            State = AdapterConnectionState.Connected;
            return true;
        }
        catch (FileNotFoundException)
        {
            CloseMaps();
            _lastError = "AC EVO shared-memory pages are not present; the game may not be running or telemetry may be disabled.";
            State = AdapterConnectionState.Connecting;
            return false;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            CloseMaps();
            _lastError = ex.Message;
            State = AdapterConnectionState.Faulted;
            return false;
        }
    }

    private void CloseMaps()
    {
        _graphicsView?.Dispose();
        _staticView?.Dispose();
        _graphicsMap?.Dispose();
        _staticMap?.Dispose();
        _graphicsView = null;
        _staticView = null;
        _graphicsMap = null;
        _staticMap = null;
    }
}
