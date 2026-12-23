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
    private const string PhysicsMapName = @"Local\acevo_pmf_physics";
    private const string GraphicsMapName = @"Local\acevo_pmf_graphics";
    private const string StaticMapName = @"Local\acevo_pmf_static";
    private const int PhysicsMapSize = 1024;
    private const int GraphicsMapSize = 8192;
    private const int StaticMapSize = 2048;

    private readonly TimeSpan _maximumAge;
    private readonly string? _serverLogPath;
    private readonly TimeSpan _logMaximumAge;
    private MemoryMappedFile? _physicsMap;
    private MemoryMappedFile? _graphicsMap;
    private MemoryMappedFile? _staticMap;
    private MemoryMappedViewAccessor? _physicsView;
    private MemoryMappedViewAccessor? _graphicsView;
    private MemoryMappedViewAccessor? _staticView;
    private string? _lastError;
    private long _samplesRead;
    private long _samplesRejected;
    private long _lastSampleTicks;
    private int _lastPhysicsPacketId = int.MinValue;
    private DateTimeOffset _lastPhysicsChange = DateTimeOffset.MinValue;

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
                var physics = new byte[PhysicsMapSize];
                if (_physicsView is not null)
                    _physicsView.ReadArray(0, physics, 0, physics.Length);
                var physicsPacketId = BitConverter.ToInt32(physics, 0);
                if (physicsPacketId != _lastPhysicsPacketId)
                {
                    _lastPhysicsPacketId = physicsPacketId;
                    _lastPhysicsChange = now;
                }
                var physicsStale = _physicsView is not null &&
                    now - _lastPhysicsChange > TimeSpan.FromSeconds(2);
                var graphics = new byte[GraphicsMapSize];
                var staticPage = new byte[StaticMapSize];
                var graphicsBytes = _graphicsView.ReadArray(0, graphics, 0, graphics.Length);
                var staticBytes = _staticView.ReadArray(0, staticPage, 0, staticPage.Length);
                if (graphicsBytes >= EvoSnapshotMapper.GraphicsMinimumSize &&
                    staticBytes >= EvoSnapshotMapper.StaticMinimumSize)
                {
                    if (physicsStale)
                    {
                        _lastError = "AC EVO: datos congelados (menú/pausa o Shared Memory desactivado); no se sirven como en vivo.";
                    }
                    else if (graphics[3852] > 0 &&
                        !EvoSnapshotMapper.TryCreateSnapshot(graphics, staticPage, physics, now, out graphicsSnapshot))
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
            // Physics page enriches the player car; graphics+static alone
            // still yield a valid grid, so a missing physics page (older
            // build, page not created yet) must not block the adapter.
            try
            {
                _physicsMap = MemoryMappedFile.OpenExisting(PhysicsMapName, MemoryMappedFileRights.Read);
                _physicsView = _physicsMap.CreateViewAccessor(0, PhysicsMapSize, MemoryMappedFileAccess.Read);
            }
            catch (Exception ex) when (ex is FileNotFoundException or IOException or UnauthorizedAccessException or ArgumentException)
            {
                _physicsView?.Dispose();
                _physicsMap?.Dispose();
                _physicsView = null;
                _physicsMap = null;
            }
            _graphicsView = _graphicsMap.CreateViewAccessor(0, GraphicsMapSize, MemoryMappedFileAccess.Read);
            _staticView = _staticMap.CreateViewAccessor(0, StaticMapSize, MemoryMappedFileAccess.Read);
            _lastError = null;
            State = AdapterConnectionState.Connected;
            return true;
        }
        catch (FileNotFoundException)
        {
            CloseMaps();
            _lastError = "Esperando a EVO: entra en sesión y activa Settings → General → Shared Memory si existe; páginas acevo_pmf_* no presentes.";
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
        _physicsView?.Dispose();
        _graphicsView?.Dispose();
        _staticView?.Dispose();
        _physicsMap?.Dispose();
        _graphicsMap?.Dispose();
        _staticMap?.Dispose();
        _physicsView = null;
        _graphicsView = null;
        _staticView = null;
        _physicsMap = null;
        _graphicsMap = null;
        _staticMap = null;
    }
}
