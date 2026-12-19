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
    private MemoryMappedFile? _graphicsMap;
    private MemoryMappedFile? _staticMap;
    private MemoryMappedViewAccessor? _graphicsView;
    private MemoryMappedViewAccessor? _staticView;
    private string? _lastError;

    public EvoSharedMemoryTelemetryAdapter(TimeSpan? maximumAge = null)
    {
        _maximumAge = maximumAge ?? TimeSpan.FromSeconds(1);
        if (_maximumAge <= TimeSpan.Zero)
            throw new ArgumentOutOfRangeException(nameof(maximumAge));
    }

    public string SimulatorId => "assetto_corsa_evo";
    public string DisplayName => "Assetto Corsa EVO";
    public AdapterConnectionState State { get; private set; } = AdapterConnectionState.Disconnected;
    public string? LastError => _lastError;

    public Task StartAsync(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        TryOpenMaps();
        return Task.CompletedTask;
    }

    public ValueTask<SessionSnapshot?> ReadLatestAsync(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (!TryOpenMaps() || _graphicsView is null || _staticView is null)
            return ValueTask.FromResult<SessionSnapshot?>(null);

        try
        {
            var graphics = new byte[GraphicsMapSize];
            var staticPage = new byte[StaticMapSize];
            if (_graphicsView.ReadArray(0, graphics, 0, graphics.Length) < EvoSnapshotMapper.GraphicsMinimumSize ||
                _staticView.ReadArray(0, staticPage, 0, staticPage.Length) < EvoSnapshotMapper.StaticMinimumSize)
                throw new InvalidDataException("AC EVO shared-memory page is smaller than the documented layout.");

            var now = DateTimeOffset.UtcNow;
            if (!EvoSnapshotMapper.TryCreateSnapshot(graphics, staticPage, now, out var snapshot) ||
                snapshot is null)
            {
                _lastError = "AC EVO shared-memory layout or active-car data is not valid for this session.";
                State = AdapterConnectionState.Connected;
                return ValueTask.FromResult<SessionSnapshot?>(null);
            }

            var validation = TelemetrySnapshotValidator.Validate(snapshot, now, _maximumAge);
            if (validation.Count > 0)
            {
                _lastError = string.Join("; ", validation.Select(issue => issue.Message));
                return ValueTask.FromResult<SessionSnapshot?>(null);
            }

            _lastError = null;
            State = AdapterConnectionState.Connected;
            return ValueTask.FromResult<SessionSnapshot?>(snapshot);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ObjectDisposedException)
        {
            _lastError = ex.Message;
            CloseMaps();
            State = AdapterConnectionState.Connecting;
            return ValueTask.FromResult<SessionSnapshot?>(null);
        }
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
