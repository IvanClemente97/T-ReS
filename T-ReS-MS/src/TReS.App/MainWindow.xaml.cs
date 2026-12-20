using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Collections.ObjectModel;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using TReS.Adapters.ACC;
using TReS.Adapters.AC1;
using TReS.Adapters.EVO;
using TReS.Adapters.F1;
using TReS.Adapters.LMU;
using TReS.Domain;
using TReS.Diagnostics;
using TReS.Telemetry;
using TReS.TrackData;

namespace TReS.App;

public partial class MainWindow : Window
{
    private static readonly Brush WaitingBrush = FrozenBrush(255, 210, 122);
    private static readonly Brush ConnectedBrush = FrozenBrush(85, 214, 190);
    private static readonly Brush MapLineBrush = FrozenBrush(74, 91, 110);
    private static readonly Brush MarkerStrokeBrush = FrozenBrush(8, 12, 18);
    private static readonly Brush MarkerLabelBrush = FrozenBrush(224, 232, 240);
    private static readonly Brush RivalBrush = FrozenBrush(126, 145, 166);

    // The map follows the display refresh (CompositionTarget.Rendering, typically
    // 60 Hz) and the coordinator polls at the same cadence, but the expensive or
    // layout-heavy panels refresh far less often: classification at most every
    // 100 ms, session labels at most every 250 ms (or when they change), adapter
    // diagnostics once a second. The static map scene (reference image + outline)
    // is rebuilt only when its key changes; while an outline is being learned its
    // polyline grows, so that rebuild is throttled to 250 ms.
    private static readonly TimeSpan ClassificationRefreshInterval = TimeSpan.FromMilliseconds(100);
    private static readonly TimeSpan SessionLabelRefreshInterval = TimeSpan.FromMilliseconds(250);
    private static readonly TimeSpan LearningSceneRebuildInterval = TimeSpan.FromMilliseconds(250);

    private readonly TelemetryAppSettings _settings;
    private readonly ObservableCollection<CarRowViewModel> _carRows = new();
    private readonly TelemetryCoordinator _coordinator;
    private readonly IReadOnlyList<ITelemetryAdapter> _adapters;
    private readonly TelemetryDiagnosticsCollector _diagnosticsCollector;
    private TrackDefinitionCatalog _trackCatalog;
    private readonly TrackOutlineRecorder _outlineRecorder = new();
    private readonly string _trackDirectory;
    private readonly Dictionary<string, Brush> _teamBrushes = new(StringComparer.OrdinalIgnoreCase);
    private readonly List<MarkerVisual> _markerPool = new();

    private bool _isClosing;
    private bool _renderingSubscribed;
    private string _lastAdapterSignature = string.Empty;
    private DateTimeOffset _lastAdapterRefreshUtc = DateTimeOffset.MinValue;
    private DateTimeOffset _lastClassificationRefreshUtc = DateTimeOffset.MinValue;
    private DateTimeOffset _lastSessionLabelRefreshUtc = DateTimeOffset.MinValue;
    private string _lastSessionIdentityKey = string.Empty;
    private string? _lastRenderedSnapshotKey;
    private string _lastMapLabelSignature = string.Empty;

    // Static scene cache: MapCanvas holds only the reference image and the
    // outline polyline. Markers live in MarkerCanvas as a reused pool, so a
    // 60 Hz frame only moves existing ellipses/labels.
    private string _staticSceneKey = string.Empty;
    private MapViewportTransform? _staticViewport;
    private DateTimeOffset _lastStaticBuildUtc = DateTimeOffset.MinValue;
    private bool _forceStaticRebuild;

    // Circuit identity / relearn state. The forced flag is bound to one exact
    // identity and cleared when the circuit changes; the suppressed flag stops
    // an old-version outline from looping forever when saving or applying the
    // relearned outline failed (the button clears it and retries).
    private string? _lastIdentityKey;
    private TrackIdentity? _currentIdentity;
    private bool _currentHasWorldPoints;
    private string? _forceRelearnIdentityKey;
    private string? _relearnSuppressedIdentityKey;

    // Reference overlay resolution + bitmap caches, keyed by identity, file
    // path and modification time so the (potentially expensive) calibration
    // fit never runs per frame.
    private OverlayState? _cachedOverlayState;
    private string _overlayBaseKey = string.Empty;
    private string _overlayFullKey = string.Empty;
    private DateTimeOffset _lastOverlayStatUtc = DateTimeOffset.MinValue;
    private BitmapImage? _cachedBitmap;
    private string _bitmapCacheKey = string.Empty;
    private string? _bitmapError;

    public MainWindow()
    {
        InitializeComponent();
        _settings = TelemetryAppSettings.Load(out var settingsError);
        _adapters = CreateAdapters(_settings);
        _coordinator = new TelemetryCoordinator(
            _adapters,
            TimeSpan.FromMilliseconds(16),
            TimeSpan.FromSeconds(2));
        _diagnosticsCollector = new TelemetryDiagnosticsCollector(_coordinator, _adapters);
        _trackDirectory = System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "T-ReS-MS", "tracks");
        _trackCatalog = TrackDefinitionCatalog.Load(_trackDirectory);
        ClassificationGrid.ItemsSource = _carRows;

        MapCanvas.SizeChanged += (_, _) =>
        {
            // A resize changes the viewport: repaint even without new telemetry.
            _forceStaticRebuild = true;
            _lastRenderedSnapshotKey = null;
        };
        Loaded += OnLoaded;
        Closing += OnClosing;
        var hint = BuildConfigurationHint(_settings, settingsError);
        ConfigHintLabel.Text = hint;
        ConfigHintLabel.ToolTip = hint;
    }

    private static Brush FrozenBrush(byte red, byte green, byte blue)
    {
        var brush = new SolidColorBrush(Color.FromRgb(red, green, blue));
        brush.Freeze();
        return brush;
    }

    private static IReadOnlyList<ITelemetryAdapter> CreateAdapters(TelemetryAppSettings settings)
    {
        var adapters = new List<ITelemetryAdapter>
        {
            new LmuUdpTelemetryAdapter(settings.LmuPort),
            new AccUdpTelemetryAdapter(
                settings.AccHost,
                settings.AccPort,
                settings.AccDisplayName,
                settings.AccConnectionPassword,
                settings.AccCommandPassword,
                settings.AccRealtimeIntervalMilliseconds),
            new F1UdpTelemetryAdapter(settings.F1Port),
            new EvoSharedMemoryTelemetryAdapter(serverLogPath: settings.EvoServerLogPath)
        };

        if (!string.IsNullOrWhiteSpace(settings.Ac1SnapshotPath))
            adapters.Add(new Ac1JsonTelemetryAdapter(settings.Ac1SnapshotPath));

        return adapters;
    }

    private async void OnLoaded(object sender, RoutedEventArgs e)
    {
        if (!_renderingSubscribed)
        {
            // Synchronised to the display refresh instead of a 33 ms timer:
            // typically 60 Hz, and frames without a newer snapshot are skipped.
            CompositionTarget.Rendering += OnRendering;
            _renderingSubscribed = true;
        }

        try
        {
            await _coordinator.StartAsync();
        }
        catch (Exception ex)
        {
            ConnectionLabel.Text = $"ERROR DE INICIO: {ex.Message}";
            ConnectionLabel.Foreground = Brushes.OrangeRed;
        }

        RefreshDashboard();
    }

    private void OnRendering(object? sender, EventArgs e)
    {
        if (!_isClosing)
            RefreshDashboard();
    }

    private async void OnClosing(object? sender, CancelEventArgs e)
    {
        if (_isClosing)
            return;

        e.Cancel = true;
        _isClosing = true;
        if (_renderingSubscribed)
        {
            CompositionTarget.Rendering -= OnRendering;
            _renderingSubscribed = false;
        }

        try
        {
            await _coordinator.DisposeAsync();
        }
        catch
        {
            // Shutdown continues even if a telemetry adapter fails to stop cleanly.
        }

        Closing -= OnClosing;
        Close();
    }

    private bool ShowReferenceImage => ReferenceImageCheckBox.IsChecked == true;
    private bool ShowOutline => OutlineCheckBox.IsChecked == true;

    private void RefreshDashboard()
    {
        var now = DateTimeOffset.UtcNow;
        var snapshots = _coordinator.GetLatestSnapshots();
        var active = SelectSnapshot(snapshots, _settings.PreferredSimulator);
        RefreshAdapterStatuses();

        if (active is null)
        {
            if (_lastSessionIdentityKey != "none")
            {
                _lastSessionIdentityKey = "none";
                _lastSessionLabelRefreshUtc = now;
                ConnectionLabel.Text = "ESPERANDO TELEMETRÍA";
                ConnectionLabel.Foreground = WaitingBrush;
                TrackLabel.Text = "Esperando datos del circuito";
                SessionPhaseLabel.Text = "Sin snapshot válido";
                CarCountLabel.Text = "—";
                ProvisionalLabel.Text = string.Empty;
            }

            if (_carRows.Count > 0 && now - _lastClassificationRefreshUtc >= ClassificationRefreshInterval)
            {
                _lastClassificationRefreshUtc = now;
                UpdateCarRows(Array.Empty<CarTelemetry>());
            }

            _currentIdentity = null;
            _currentHasWorldPoints = false;
            UpdateRelearnButtonState();
            SetLayerControlsVisible(false);
            _lastRenderedSnapshotKey = null;
            RenderEmptyMap("La aplicación está escuchando. Esperando datos válidos del simulador.");
            return;
        }

        // Map first, at full refresh rate, but only when the snapshot (or the
        // canvas size / visible layers) actually changed: repainting identical
        // data at 60 Hz would just burn CPU.
        var snapshotKey =
            $"{active.SimulatorId}|{active.SourceTimestamp.UtcTicks}|{active.TrackId}|{active.TrackLayout}" +
            $"|{MapCanvas.ActualWidth:0}x{MapCanvas.ActualHeight:0}|img:{ShowReferenceImage}|outline:{ShowOutline}";
        if (snapshotKey != _lastRenderedSnapshotKey)
        {
            _lastRenderedSnapshotKey = snapshotKey;
            RenderMap(active);
        }

        var sessionIdentityKey =
            $"{active.SimulatorId}|{active.TrackId}|{active.TrackName}|{active.TrackLayout}" +
            $"|{active.Phase}|{active.Cars.Count}|{active.IsProvisional}";
        if (sessionIdentityKey != _lastSessionIdentityKey ||
            now - _lastSessionLabelRefreshUtc >= SessionLabelRefreshInterval)
        {
            _lastSessionIdentityKey = sessionIdentityKey;
            _lastSessionLabelRefreshUtc = now;
            ConnectionLabel.Text = $"{active.SimulatorId.ToUpperInvariant()} · DATOS RECIBIDOS";
            ConnectionLabel.Foreground = ConnectedBrush;
            TrackLabel.Text = _trackCatalog.TryGet(active.SimulatorId, active.TrackId, active.TrackName, active.TrackLayout, out var trackDefinition) && trackDefinition is not null
                ? string.IsNullOrWhiteSpace(trackDefinition.Layout) ? trackDefinition.DisplayName : $"{trackDefinition.DisplayName} · {trackDefinition.Layout}"
                : BuildTrackLabel(active);
            SessionPhaseLabel.Text = active.Phase.ToString();
            CarCountLabel.Text = active.Cars.Count.ToString(CultureInfo.InvariantCulture);
            ProvisionalLabel.Text = active.IsProvisional ? "CLASIFICACIÓN PROVISIONAL" : string.Empty;
        }

        if (now - _lastClassificationRefreshUtc >= ClassificationRefreshInterval)
        {
            _lastClassificationRefreshUtc = now;
            UpdateCarRows(active.Cars);
        }
    }

    private static SessionSnapshot? SelectSnapshot(
        IReadOnlyList<SessionSnapshot> snapshots,
        string? preferredSimulator)
    {
        if (snapshots.Count == 0)
            return null;

        if (!string.IsNullOrWhiteSpace(preferredSimulator))
        {
            var preferred = snapshots.FirstOrDefault(snapshot =>
                string.Equals(snapshot.SimulatorId, preferredSimulator, StringComparison.OrdinalIgnoreCase));
            if (preferred is not null)
                return preferred;
        }

        return snapshots.OrderByDescending(snapshot => snapshot.SourceTimestamp).FirstOrDefault();
    }

    private static string BuildTrackLabel(SessionSnapshot snapshot)
    {
        var track = string.IsNullOrWhiteSpace(snapshot.TrackName) ? "Circuito no identificado" : snapshot.TrackName;
        return string.IsNullOrWhiteSpace(snapshot.TrackLayout) ? track : $"{track} · {snapshot.TrackLayout}";
    }

    private void UpdateCarRows(IReadOnlyList<CarTelemetry> cars)
    {
        var rows = cars
            .OrderBy(car => car.OverallPosition.HasValue ? 0 : 1)
            .ThenBy(car => car.OverallPosition ?? int.MaxValue)
            .Select(car => new CarRowViewModel(
                car.OverallPosition?.ToString(CultureInfo.InvariantCulture) ?? "—",
                car.ClassPosition?.ToString(CultureInfo.InvariantCulture) ?? "—",
                car.RaceNumber?.ToString(CultureInfo.InvariantCulture) ?? "—",
                car.IsPlayer ? $"{car.Driver.DisplayName} ★" : car.Driver.DisplayName,
                car.Driver.CarModel ?? "—",
                car.Driver.TeamName ?? "—",
                car.Driver.VehicleClass ?? "—",
                car.CompletedLaps?.ToString(CultureInfo.InvariantCulture) ?? "—",
                FormatLapTime(car.LastLap),
                FormatLapTime(car.BestLap),
                FormatLeaderGap(car),
                FormatIntervalGap(car),
                FormatAge(car.LastUpdatedAt)))
            .ToArray();

        if (_carRows.SequenceEqual(rows))
            return;

        _carRows.Clear();
        foreach (var row in rows)
            _carRows.Add(row);
    }

    private static string FormatLapTime(TimeSpan? time) =>
        time is null ? "—" : $"{(int)time.Value.TotalMinutes}:{time.Value.Seconds:00}.{time.Value.Milliseconds:000}";

    private static string FormatLeaderGap(CarTelemetry car)
    {
        if (car.OverallPosition == 1)
            return "Líder";
        return FormatGapValue(car.LeaderGap ?? car.Gap);
    }

    private static string FormatIntervalGap(CarTelemetry car)
    {
        // The leader has nobody ahead: an em dash, never a fake 0.000.
        if (car.OverallPosition == 1)
            return "—";
        return FormatGapValue(car.IntervalGap);
    }

    private static string FormatGapValue(GapMeasurement? gap)
    {
        if (gap is null)
            return "—";

        return gap.Unit switch
        {
            GapUnit.Seconds => $"+{gap.Value:0.000}",
            GapUnit.Laps => $"+{gap.Value:0.##}v",
            GapUnit.Meters => $"+{gap.Value:0}m",
            GapUnit.Kilometers => $"+{gap.Value:0.000}km",
            GapUnit.TrackProgress => $"+{gap.Value:P1}",
            _ => "—"
        };
    }

    private static string FormatAge(DateTimeOffset? updatedAt)
    {
        if (updatedAt is null)
            return "—";

        var age = DateTimeOffset.UtcNow - updatedAt.Value;
        if (age < TimeSpan.Zero)
            age = TimeSpan.Zero;
        return age.TotalSeconds < 10
            ? $"{age.TotalSeconds:0.0}s"
            : $"{age.TotalSeconds:0}s";
    }

    private void RefreshAdapterStatuses()
    {
        // Counters change on almost every poll, so refreshing this panel at render rate
        // only recreates its items 60 times a second. Once a second is plenty here.
        var now = DateTimeOffset.UtcNow;
        if (now - _lastAdapterRefreshUtc < TimeSpan.FromSeconds(1))
            return;

        _lastAdapterRefreshUtc = now;
        var diagnostics = _diagnosticsCollector.GetSnapshot();
        var signature = string.Join("|", diagnostics.Select(item =>
            $"{item.SimulatorId}:{item.State}:{item.PacketsReceived}:{item.PacketsRejected}:{item.SamplesRead}:{item.SamplesRejected}:{item.PollCount}:{item.StatusDetail}:{item.LastError}"));
        if (signature == _lastAdapterSignature)
            return;

        _lastAdapterSignature = signature;
        AdapterStatusItems.ItemsSource = diagnostics.Select(item => new AdapterStatusRowViewModel(
            item.DisplayName,
            FormatAdapterState(item.State),
            FormatTraffic(item),
            FormatAge(item.LastPacketAt ?? item.LastSampleAt ?? item.LastSnapshotAt),
            item.StatusDetail ?? item.LastError ?? string.Empty)).ToArray();
    }

    private static string FormatTraffic(AdapterDiagnostics diagnostics)
    {
        var source = diagnostics.PacketsReceived > 0
            ? $"RX {diagnostics.PacketsReceived} · descartados {diagnostics.PacketsRejected}"
            : $"muestras {diagnostics.SamplesRead} · rechazadas {diagnostics.SamplesRejected}";
        var average = diagnostics.AverageLatencyMilliseconds is double ms ? $"{ms:0.0} ms" : "— ms";
        return $"{source} · snapshots {diagnostics.SnapshotsPublished} · poll {average}";
    }

    private static string FormatAdapterState(AdapterConnectionState state) => state switch
    {
        AdapterConnectionState.Connected => "Conectado / escuchando",
        AdapterConnectionState.Connecting => "Buscando simulador",
        AdapterConnectionState.Faulted => "Error",
        _ => "Desconectado"
    };

    private string BuildConfigurationHint(TelemetryAppSettings settings, string? error)
    {
        var hints = new List<string>
        {
            $"Configuración: {TelemetryAppSettings.SettingsPath}"
        };
        if (string.IsNullOrWhiteSpace(settings.Ac1SnapshotPath))
            hints.Add("AC1: configura ac1SnapshotPath para activar el puente JSON");
        if (string.IsNullOrWhiteSpace(settings.EvoServerLogPath))
            hints.Add("EVO: log dedicado opcional");
        hints.Add($"Pistas: {_trackDirectory} ({_trackCatalog.Count} cargadas)");
        if (_trackCatalog.LoadErrors.Count > 0)
            hints.Add($"Pistas con error: {string.Join("; ", _trackCatalog.LoadErrors)}");
        if (!string.IsNullOrWhiteSpace(error))
            hints.Add($"Error settings.json: {error}");
        return string.Join("  ·  ", hints);
    }

    private void RenderMap(SessionSnapshot snapshot)
    {
        // The circuit identity always comes from the live session telemetry
        // (simulator + track id/name + layout). A catalog definition, whether
        // user-calibrated or previously learned for this exact circuit, wins.
        // Identity and world coordinates do not depend on the UDP format
        // version, so a learned outline is correctly reused across formats.
        var identity = new TrackIdentity(
            snapshot.SimulatorId, snapshot.TrackId, snapshot.TrackLayout, snapshot.TrackName);
        var worldPoints = snapshot.Cars
            .Select((car, index) => new { Car = car, Index = index, Point = GetWorldPoint(car) })
            .Where(item => item.Point is not null)
            .Select(item => new MapPoint(item.Car, item.Index, item.Point!.Value.X, item.Point.Value.Y))
            .ToArray();

        if (_lastIdentityKey is not null && _lastIdentityKey != identity.Key)
        {
            // Changing circuit clears any forced relearn for the old one and
            // restarts learning, so outlines can never cross circuits.
            if (_forceRelearnIdentityKey != identity.Key)
                _forceRelearnIdentityKey = null;
            _relearnSuppressedIdentityKey = null;
            _outlineRecorder.Reset();
        }

        _lastIdentityKey = identity.Key;
        _currentIdentity = identity;
        _currentHasWorldPoints = worldPoints.Length > 0;
        UpdateRelearnButtonState();

        _trackCatalog.TryGet(snapshot.SimulatorId, snapshot.TrackId, snapshot.TrackName, snapshot.TrackLayout, out var definition);
        var overlay = ResolveOverlay(snapshot, identity, definition);
        SetLayerControlsVisible(overlay.Resolved is not null);

        // Exact XY always wins over progress projection. A catalog definition
        // is only used when it can place the cars from their real coordinates
        // (learned outline in world coordinates, or a user calibration), or
        // when the source gives no XY at all and projection is the labelled
        // fallback. An uncalibrated catalog geometry must never demote exact
        // positions to approximate ones.
        var usable = definition is not null &&
                     (worldPoints.Length == 0 || definition.IsLearnedOutline || definition.Calibration is not null);

        // An outline learned by an older version is kept on screen (cars are
        // still exact XY) while the recorder relearns in parallel; the new
        // outline replaces it only once a full lap closes. Without XY there
        // is nothing to relearn from, so the old outline is used as before.
        var oldLearned = definition is { IsLearnedOutline: true } &&
                         definition.LearnedVersion < LearnedTrackOutlineStore.CurrentLearnedVersion;
        var forced = identity.IsKnown && _forceRelearnIdentityKey == identity.Key;
        var relearnActive = identity.IsKnown && worldPoints.Length > 0 &&
                            (forced || (oldLearned && _relearnSuppressedIdentityKey != identity.Key));

        TrackOutlineState? outline = null;
        var saveFailed = false;
        var savedButNotApplied = false;
        if (identity.IsKnown && worldPoints.Length > 0 && (!usable || relearnActive))
        {
            var reference = worldPoints.FirstOrDefault(point => point.Car.IsPlayer) ?? worldPoints[0];
            outline = _outlineRecorder.Observe(
                identity,
                reference.Car.ParticipantId,
                new TrackCoordinate(reference.X, reference.Y),
                reference.Car.LapProgress ?? reference.Car.Position?.Progress,
                reference.Car.CompletedLaps);

            if (outline is { JustClosed: true })
            {
                if (TrySaveLearnedOutline(identity, outline.Points))
                {
                    _trackCatalog = TrackDefinitionCatalog.Load(_trackDirectory);
                    _forceRelearnIdentityKey = null;
                    _relearnSuppressedIdentityKey = null;
                    if (_trackCatalog.TryGet(snapshot.SimulatorId, snapshot.TrackId,
                            snapshot.TrackName, snapshot.TrackLayout, out var learned) &&
                        learned is not null &&
                        !(learned.IsLearnedOutline &&
                          learned.LearnedVersion < LearnedTrackOutlineStore.CurrentLearnedVersion))
                    {
                        overlay = ResolveOverlay(snapshot, identity, learned);
                        SetLayerControlsVisible(overlay.Resolved is not null);
                        RenderTrackDefinition(snapshot, identity, learned, overlay,
                            modeOverride: "POSICIONES XY EXACTAS · TRAZADO APRENDIDO",
                            messagePrefix: $"{identity.EffectiveDisplayName}: coches en su XY real; trazado aprendido y guardado (v{LearnedTrackOutlineStore.CurrentLearnedVersion}).");
                        return;
                    }

                    // Saved, but the catalog still applies another definition
                    // for this circuit (e.g. a duplicate user file wins).
                    // Say so and do not loop relearning against a closed recorder.
                    savedButNotApplied = true;
                    _relearnSuppressedIdentityKey = identity.Key;
                    _trackCatalog.TryGet(snapshot.SimulatorId, snapshot.TrackId, snapshot.TrackName, snapshot.TrackLayout, out definition);
                    usable = definition is not null &&
                             (worldPoints.Length == 0 || definition.IsLearnedOutline || definition.Calibration is not null);
                    overlay = ResolveOverlay(snapshot, identity, definition);
                    SetLayerControlsVisible(overlay.Resolved is not null);
                }
                else
                {
                    saveFailed = true;
                    _forceRelearnIdentityKey = null;
                    if (relearnActive)
                        _relearnSuppressedIdentityKey = identity.Key;
                }

                relearnActive = false;
                forced = false;
            }
        }

        if (usable && definition is not null)
        {
            string? modeOverride = null;
            string? messagePrefix = null;
            if (relearnActive)
            {
                var coverage = outline?.Coverage ?? 0;
                modeOverride = definition.IsLearnedOutline
                    ? $"POSICIONES XY EXACTAS · TRAZADO APRENDIDO v{definition.LearnedVersion} · REAPRENDIENDO ({coverage:P0})"
                    : $"POSICIONES XY EXACTAS · REAPRENDIENDO TRAZADO ({coverage:P0})";
                messagePrefix = $"{identity.EffectiveDisplayName}: se conserva el trazado actual hasta completar la vuelta de reaprendizaje.";
            }
            else if (saveFailed)
            {
                messagePrefix = $"{identity.EffectiveDisplayName}: no se pudo guardar el trazado reaprendido; se conserva el anterior.";
            }
            else if (savedButNotApplied)
            {
                messagePrefix = $"{identity.EffectiveDisplayName}: trazado reaprendido y guardado, pero el catálogo sigue aplicando otra definición para este circuito.";
            }

            RenderTrackDefinition(snapshot, identity, definition, overlay, modeOverride, messagePrefix);
            return;
        }

        if (worldPoints.Length > 0)
        {
            // No usable outline for this circuit yet: learn it from the
            // reference car's trajectory while drawing the cars at their real
            // XY positions. Unknown circuit identity is never learned or
            // persisted, so outlines cannot cross circuits.
            RenderWorldPoints(worldPoints, outline?.Points, outline?.IsClosed ?? false, overlay, identity);
            string mode;
            string message;
            if (!identity.IsKnown)
            {
                mode = "POSICIONES XY EXACTAS · SIN TRAZADO";
                message = "Posiciones XY reales. El simulador no identifica el circuito: no se aprende ni se aplica ningún trazado.";
            }
            else if (outline is { IsClosed: true })
            {
                mode = "POSICIONES XY EXACTAS · TRAZADO APRENDIDO";
                message = saveFailed
                    ? $"{identity.EffectiveDisplayName}: coches en su XY real; contorno aprendido en esta sesión, pero no se pudo guardar."
                    : savedButNotApplied
                        ? $"{identity.EffectiveDisplayName}: coches en su XY real; trazado guardado, pero el catálogo sigue aplicando otra definición."
                        : $"{identity.EffectiveDisplayName}: coches en su XY real; contorno = trayectoria real aprendida en esta sesión.";
            }
            else if (forced || relearnActive)
            {
                mode = $"POSICIONES XY EXACTAS · REAPRENDIENDO TRAZADO ({(outline?.Coverage ?? 0):P0})";
                message = $"{identity.EffectiveDisplayName}: reaprendiendo el trazado; da una vuelta completa para sustituirlo.";
            }
            else
            {
                mode = "POSICIONES XY EXACTAS · APRENDIENDO TRAZADO";
                message = outline is null
                    ? $"{identity.EffectiveDisplayName}: esperando trayectoria para aprender el trazado."
                    : $"{identity.EffectiveDisplayName}: aprendiendo trazado ({outline.Coverage:P0}). Da una vuelta completa para ver el circuito entero.";
            }

            (mode, message) = AppendOverlayInfo(mode, message, overlay);
            SetMapLabels(mode, message, centered: false);
            return;
        }

        var progressPoints = snapshot.Cars
            .Select((car, index) => new
            {
                Car = car,
                Index = index,
                Progress = car.LapProgress ??
                    (car.Position?.Kind == PositionKind.TrackProgress ? car.Position.Progress : null)
            })
            .Where(item => item.Progress.HasValue)
            .ToArray();

        if (progressPoints.Length > 0)
        {
            RenderProgressPoints(
                progressPoints.Select(item => new MapPoint(item.Car, item.Index, item.Progress!.Value, 0)).ToArray(),
                identity);
            var mode = "PROGRESO DE VUELTA (APROX.) · SIN TRAZADO";
            var message = "Sin coordenadas XY ni trazado para este circuito: esto es solo progreso de vuelta, no el mapa del circuito.";
            if (overlay.Resolved is not null)
                message += " La imagen original calibrada necesita coordenadas XY o un trazado para situar los coches.";
            else if (overlay.Reference is not null)
                message += $" Imagen original no aplicada: {overlay.Error ?? "calibración insuficiente"}.";
            SetMapLabels(mode, message, centered: false);
            return;
        }

        if (overlay.Resolved is not null && RenderReferenceOnly(overlay, identity))
        {
            var mode = ShowReferenceImage
                ? "SIN COORDENADAS · IMAGEN ORIGINAL CALIBRADA"
                : "SIN COORDENADAS";
            var message = "La fuente no proporciona coordenadas válidas para dibujar los coches.";
            (mode, message) = AppendOverlayInfo(mode, message, overlay, modeAlreadyTagged: true);
            SetMapLabels(mode, message, centered: false);
            return;
        }

        var emptyMessage = "La fuente no proporciona coordenadas válidas para dibujar los coches.";
        if (overlay.Reference is not null && overlay.Resolved is null)
            emptyMessage += $" Imagen original no aplicada: {overlay.Error ?? "calibración insuficiente"}.";
        RenderEmptyMap(emptyMessage, "SIN COORDENADAS");
    }

    private bool TrySaveLearnedOutline(TrackIdentity identity, IReadOnlyList<TrackCoordinate> points)
    {
        try
        {
            LearnedTrackOutlineStore.Save(_trackDirectory, identity, points);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            // Learning continues in memory; persistence failure must not break the dashboard.
            return false;
        }
    }

    private void RenderTrackDefinition(
        SessionSnapshot snapshot,
        TrackIdentity identity,
        TrackDefinition track,
        OverlayState overlay,
        string? modeOverride = null,
        string? messagePrefix = null)
    {
        TrackMapTransform? transform = null;
        if (track.Calibration is not null)
            TrackMapTransform.TryCreate(track.Calibration, out transform);

        var projected = new List<MapPoint>();
        var exactCount = 0;
        var projectedCount = 0;
        for (var index = 0; index < snapshot.Cars.Count; index++)
        {
            var car = snapshot.Cars[index];
            var position = car.Position;
            if (position is null && car.WorldPosition is null)
                continue;

            TrackCoordinate coordinate;
            var success = false;
            var exact = false;
            if (transform is not null && car.WorldPosition is { Kind: PositionKind.World3D } world &&
                world.X is double wx && world.Y is double wy && world.Z is double wz)
            {
                success = transform.TryProject(wx, wy, wz, out coordinate);
                exact = success;
            }
            else if (transform is not null && car.WorldPosition is { Kind: PositionKind.TrackLocal2D } local &&
                     local.X is double lx && local.Y is double ly)
            {
                success = transform.TryProject(lx, 0, ly, out coordinate);
                exact = success;
            }
            else if (position is { Kind: PositionKind.TrackProgress, Progress: double progress } &&
                     car.WorldPosition is null)
            {
                // Last resort only, and labelled approximate in the UI: the
                // source gave no real coordinates for this car.
                success = TrackMapProjection.TryProjectProgress(track, progress, out coordinate);
            }
            else if (transform is not null && position is { Kind: PositionKind.World3D } &&
                     position.X is double worldX && position.Y is double worldY && position.Z is double worldZ)
            {
                success = transform.TryProject(worldX, worldY, worldZ, out coordinate);
                exact = success;
            }
            else if (transform is not null && position is { Kind: PositionKind.TrackLocal2D } &&
                     position.X is double localX && position.Y is double localY)
            {
                success = transform.TryProject(localX, 0, localY, out coordinate);
                exact = success;
            }
            else
            {
                coordinate = default;
            }

            if (success)
            {
                projected.Add(new MapPoint(car, index, coordinate.X, coordinate.Y));
                if (exact) exactCount++; else projectedCount++;
            }
        }

        var width = MapCanvas.ActualWidth;
        var height = MapCanvas.ActualHeight;
        if (width < 80 || height < 80 || track.Centerline.Count < 2)
        {
            UpdateMarkers(Array.Empty<CanvasMarker>());
            return;
        }

        // Bounds come from the centerline only: a miscalibrated marker far away must
        // not shrink the whole track. The canvas clips markers outside the bounds.
        // Uniform scale on both axes keeps the real proportions (MapViewportTransform).
        const double margin = 30;
        var minX = track.Centerline.Min(point => point.X);
        var maxX = track.Centerline.Max(point => point.X);
        var minY = track.Centerline.Min(point => point.Y);
        var maxY = track.Centerline.Max(point => point.Y);
        if (!MapViewportTransform.TryCreate(minX, maxX, minY, maxY, width, height, margin, out var viewport))
        {
            UpdateMarkers(Array.Empty<CanvasMarker>());
            return;
        }

        var prefix = $"track|{identity.Key}|";
        var sceneKey = prefix +
            $"{RuntimeHelpers.GetHashCode(track)}|v{track.LearnedVersion}|{track.Centerline.Count}" +
            $"|{width:0}x{height:0}|img:{(ShowReferenceImage ? overlay.Key : "off")}|outline:{ShowOutline}";
        EnsureStaticScene(prefix, sceneKey, viewport, throttle: false, () =>
        {
            // Reference image below, learned/catalog outline above it; cars
            // (exact XY) are drawn over both in the marker canvas.
            if (ShowReferenceImage)
                AddReferenceImage(viewport, overlay);
            if (ShowOutline)
                AddOutline(viewport, track.Centerline, closed: true);
        }, out var effectiveViewport);
        var effective = effectiveViewport ?? viewport;

        UpdateMarkers(projected.Select(marker =>
        {
            var mapped = effective.ToViewport(new TrackCoordinate(marker.X, marker.Y));
            return new CanvasMarker(marker.Car, marker.Index, mapped.X, mapped.Y);
        }).ToArray());

        var outlineSource = track.IsLearnedOutline
            ? "contorno aprendido de la trayectoria real"
            : "geometría de catálogo calibrada por el usuario";
        string mode;
        string message;
        var centered = false;
        if (projected.Count == 0)
        {
            mode = modeOverride ?? "GEOMETRÍA CARGADA";
            message = track.Calibration is null
                ? "Circuito cargado. XYZ/2D requiere una calibración de tres puntos; TrackProgress se proyecta automáticamente."
                : "Circuito calibrado. Esperando posiciones compatibles.";
            centered = true;
        }
        else if (projectedCount == 0)
        {
            mode = track.IsLearnedOutline
                ? "POSICIONES XY EXACTAS · TRAZADO APRENDIDO"
                : "POSICIONES XY EXACTAS · GEOMETRÍA CALIBRADA";
            message = $"Coches en su XY real sobre {outlineSource}.";
        }
        else if (exactCount == 0)
        {
            mode = "POSICIONES PROYECTADAS (APROX.)";
            message = $"Sin XY de la fuente: posiciones estimadas por progreso sobre {outlineSource}.";
        }
        else
        {
            mode = "XY EXACTAS + PROYECTADAS (APROX.)";
            message = $"{exactCount} coches en su XY real y {projectedCount} estimados por progreso sobre {outlineSource}.";
        }

        // A relearn label claims exact XY, so only use it when the markers
        // really are exact (never to dress up projected positions).
        if (modeOverride is not null && exactCount > 0 && projectedCount == 0)
            mode = modeOverride;
        if (!string.IsNullOrWhiteSpace(messagePrefix))
            message = $"{messagePrefix} {message}";

        (mode, message) = AppendOverlayInfo(mode, message, overlay);
        SetMapLabels(mode, message, centered);
    }

    private void RenderWorldPoints(
        IReadOnlyList<MapPoint> points,
        IReadOnlyList<TrackCoordinate>? outline,
        bool outlineClosed,
        OverlayState overlay,
        TrackIdentity identity)
    {
        var width = MapCanvas.ActualWidth;
        var height = MapCanvas.ActualHeight;
        if (width < 80 || height < 80 || points.Count == 0)
        {
            UpdateMarkers(Array.Empty<CanvasMarker>());
            return;
        }

        const double margin = 30;
        var visibleOutline = ShowOutline ? outline : null;
        var hasImage = ShowReferenceImage && overlay.Resolved is not null &&
                       EnsureBitmap(overlay) is BitmapImage bitmap && bitmap.PixelWidth > 0;

        double minX, maxX, minY, maxY;
        string sceneKey;
        var throttle = false;
        var dynamicViewport = false;
        var prefix = $"world|{identity.Key}|";

        if (hasImage)
        {
            var imageBounds = ImageWorldBounds(overlay);
            if (visibleOutline is { Count: >= 2 } && outlineClosed)
            {
                // Complete learned outline: its bounds win, image may crop.
                (minX, maxX, minY, maxY) = BoundsOf(visibleOutline);
                sceneKey = prefix + $"closed|{visibleOutline.Count}|{width:0}x{height:0}|img:{overlay.Key}|outline:{ShowOutline}";
            }
            else if (visibleOutline is { Count: >= 2 })
            {
                // Still learning: union with the calibrated image keeps the
                // whole circuit in view while the polyline grows (throttled).
                var outlineBounds = BoundsOf(visibleOutline);
                minX = Math.Min(outlineBounds.MinX, imageBounds.MinX);
                maxX = Math.Max(outlineBounds.MaxX, imageBounds.MaxX);
                minY = Math.Min(outlineBounds.MinY, imageBounds.MinY);
                maxY = Math.Max(outlineBounds.MaxY, imageBounds.MaxY);
                sceneKey = prefix + $"learning|{visibleOutline.Count}|{width:0}x{height:0}|img:{overlay.Key}|outline:{ShowOutline}";
                throttle = true;
            }
            else
            {
                // Only the calibrated image: bounds are its corners in world
                // coordinates; exact XY cars are drawn over it.
                (minX, maxX, minY, maxY) = imageBounds;
                sceneKey = prefix + $"image|{width:0}x{height:0}|img:{overlay.Key}|outline:{ShowOutline}";
            }
        }
        else if (visibleOutline is { Count: >= 2 } && outlineClosed)
        {
            (minX, maxX, minY, maxY) = BoundsOf(visibleOutline);
            sceneKey = prefix + $"closed|{visibleOutline.Count}|{width:0}x{height:0}|img:off|outline:{ShowOutline}";
        }
        else if (visibleOutline is { Count: >= 2 })
        {
            var boundsPoints = points.Select(point => new TrackCoordinate(point.X, point.Y))
                .Concat(visibleOutline)
                .ToArray();
            (minX, maxX, minY, maxY) = BoundsOf(boundsPoints);
            sceneKey = prefix + $"learning|{visibleOutline.Count}|{width:0}x{height:0}|img:off|outline:{ShowOutline}";
            throttle = true;
        }
        else
        {
            // No outline and no image: bounds follow the cars, so the viewport
            // is dynamic and only the (empty) static scene is cached.
            var boundsPoints = points.Select(point => new TrackCoordinate(point.X, point.Y)).ToArray();
            (minX, maxX, minY, maxY) = BoundsOf(boundsPoints);
            sceneKey = prefix + $"empty|{width:0}x{height:0}|img:off|outline:{ShowOutline}";
            dynamicViewport = true;
        }

        if (!MapViewportTransform.TryCreate(minX, maxX, minY, maxY, width, height, margin, out var viewport))
        {
            UpdateMarkers(Array.Empty<CanvasMarker>());
            return;
        }

        MapViewportTransform effective;
        if (dynamicViewport)
        {
            EnsureStaticScene(prefix, sceneKey, null, throttle: false, () => { }, out _);
            effective = viewport;
        }
        else
        {
            EnsureStaticScene(prefix, sceneKey, viewport, throttle, () =>
            {
                if (hasImage)
                    AddReferenceImage(viewport, overlay);
                if (visibleOutline is { Count: >= 2 })
                    AddOutline(viewport, visibleOutline, outlineClosed);
            }, out var effectiveViewport);
            // While a learning rebuild is throttled, markers keep using the
            // viewport the visible polyline was drawn with, so cars and
            // outline never disagree; the scene catches up within 250 ms.
            effective = effectiveViewport ?? viewport;
        }

        UpdateMarkers(points.Select(point =>
        {
            var mapped = effective.ToViewport(new TrackCoordinate(point.X, point.Y));
            return new CanvasMarker(point.Car, point.Index, mapped.X, mapped.Y);
        }).ToArray());
    }

    private void RenderProgressPoints(IReadOnlyList<MapPoint> points, TrackIdentity identity)
    {
        var width = MapCanvas.ActualWidth;
        var height = MapCanvas.ActualHeight;
        if (width < 80 || height < 80)
        {
            UpdateMarkers(Array.Empty<CanvasMarker>());
            return;
        }

        const double margin = 24;
        var y = height / 2;
        var prefix = $"progress|{identity.Key}|";
        EnsureStaticScene(prefix, prefix + $"{width:0}x{height:0}", null, throttle: false, () =>
        {
            MapCanvas.Children.Add(new Line
            {
                X1 = margin,
                X2 = width - margin,
                Y1 = y,
                Y2 = y,
                Stroke = MapLineBrush,
                StrokeThickness = 3,
                IsHitTestVisible = false
            });
        }, out _);

        UpdateMarkers(points.Select(point => new CanvasMarker(
            point.Car,
            point.Index,
            margin + Math.Clamp(point.X, 0, 1) * (width - 2 * margin),
            y)).ToArray());
    }

    private bool RenderReferenceOnly(OverlayState overlay, TrackIdentity identity)
    {
        var width = MapCanvas.ActualWidth;
        var height = MapCanvas.ActualHeight;
        if (width < 80 || height < 80 || overlay.Resolved is null || EnsureBitmap(overlay) is null)
            return false;

        var (minX, maxX, minY, maxY) = ImageWorldBounds(overlay);
        if (!MapViewportTransform.TryCreate(minX, maxX, minY, maxY, width, height, 30, out var viewport))
            return false;

        var prefix = $"reference|{identity.Key}|";
        EnsureStaticScene(prefix,
            prefix + $"{width:0}x{height:0}|img:{(ShowReferenceImage ? overlay.Key : "off")}",
            viewport, throttle: false, () =>
            {
                if (ShowReferenceImage)
                    AddReferenceImage(viewport, overlay);
            }, out _);
        UpdateMarkers(Array.Empty<CanvasMarker>());
        return true;
    }

    private void RenderEmptyMap(string message, string mode = "")
    {
        var prefix = "empty|";
        EnsureStaticScene(prefix,
            prefix + $"{MapCanvas.ActualWidth:0}x{MapCanvas.ActualHeight:0}",
            null, throttle: false, () => { }, out _);
        UpdateMarkers(Array.Empty<CanvasMarker>());
        SetMapLabels(mode, message, centered: true);
    }

    /// <summary>
    /// Rebuilds the static scene only when its key changes. Learning scenes
    /// (growing polyline) rebuild at most every 250 ms unless forced; the
    /// returned viewport is the one the visible scene was drawn with.
    /// </summary>
    private void EnsureStaticScene(
        string prefix,
        string sceneKey,
        MapViewportTransform? viewport,
        bool throttle,
        Action build,
        out MapViewportTransform? effectiveViewport)
    {
        if (!_forceStaticRebuild && sceneKey == _staticSceneKey)
        {
            effectiveViewport = _staticViewport;
            return;
        }

        var now = DateTimeOffset.UtcNow;
        if (throttle && !_forceStaticRebuild &&
            _staticSceneKey.StartsWith(prefix, StringComparison.Ordinal) &&
            now - _lastStaticBuildUtc < LearningSceneRebuildInterval)
        {
            effectiveViewport = _staticViewport;
            return;
        }

        MapCanvas.Children.Clear();
        build();
        _staticSceneKey = sceneKey;
        _staticViewport = viewport;
        _lastStaticBuildUtc = now;
        _forceStaticRebuild = false;
        effectiveViewport = viewport;
    }

    private static (double MinX, double MaxX, double MinY, double MaxY) BoundsOf(
        IReadOnlyList<TrackCoordinate> points) =>
        (points.Min(point => point.X), points.Max(point => point.X),
         points.Min(point => point.Y), points.Max(point => point.Y));

    /// <summary>
    /// Finds and resolves the reference image for this circuit, caching the
    /// result by identity + file + modification time (the file is stat'ed at
    /// most once a second). The definition may be null when the calibration
    /// stands on its own (world points or a direct transform).
    /// Assumed TrackData API: ReferenceImageOverlay.TryResolveReferenceOverlay(reference,
    /// definition, out ResolvedReferenceOverlay?, out string?).
    /// </summary>
    private OverlayState ResolveOverlay(SessionSnapshot snapshot, TrackIdentity identity, TrackDefinition? definition)
    {
        if (!_trackCatalog.TryGetReferenceImage(
                snapshot.SimulatorId, snapshot.TrackId, snapshot.TrackName, snapshot.TrackLayout,
                out var reference) ||
            reference is null)
        {
            return OverlayState.None;
        }

        string resolvedPath;
        try
        {
            resolvedPath = string.IsNullOrWhiteSpace(reference.ImagePath)
                ? string.Empty
                : System.IO.Path.IsPathRooted(reference.ImagePath)
                    ? reference.ImagePath
                    : System.IO.Path.GetFullPath(System.IO.Path.Combine(_trackDirectory, reference.ImagePath));
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            resolvedPath = reference.ImagePath ?? string.Empty;
        }

        var definitionKey = definition is null
            ? "null"
            : $"{RuntimeHelpers.GetHashCode(definition)}:v{definition.LearnedVersion}:{definition.Centerline.Count}";
        var baseKey = $"{identity.Key}|{RuntimeHelpers.GetHashCode(reference)}|{definitionKey}|{resolvedPath}";
        var now = DateTimeOffset.UtcNow;
        if (_cachedOverlayState is not null && baseKey == _overlayBaseKey &&
            now - _lastOverlayStatUtc < TimeSpan.FromSeconds(1))
        {
            return _cachedOverlayState;
        }

        long mtimeTicks = 0;
        try
        {
            if (resolvedPath.Length > 0)
                mtimeTicks = File.GetLastWriteTimeUtc(resolvedPath).Ticks;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            mtimeTicks = 0;
        }

        _lastOverlayStatUtc = now;
        var fullKey = $"{baseKey}|{mtimeTicks}";
        if (_cachedOverlayState is not null && fullKey == _overlayFullKey)
            return _cachedOverlayState;

        ResolvedReferenceOverlay? resolved = null;
        string? error = null;
        bool ok;
        try
        {
            ok = ReferenceImageOverlay.TryResolveReferenceOverlay(reference, definition, out resolved, out error);
        }
        catch (Exception ex)
        {
            // A malformed reference definition must not break the map.
            ok = false;
            resolved = null;
            error = ex.Message;
        }

        var state = new OverlayState(
            reference,
            ok ? resolved : null,
            ok && resolved is not null ? null : error ?? "calibración insuficiente",
            resolvedPath,
            mtimeTicks,
            fullKey);
        _cachedOverlayState = state;
        _overlayBaseKey = baseKey;
        _overlayFullKey = fullKey;
        return state;
    }

    private BitmapImage? EnsureBitmap(OverlayState overlay)
    {
        if (overlay.Resolved is null)
            return null;

        var key = $"{overlay.ResolvedImagePath}|{overlay.ImageMtimeTicks}";
        if (key == _bitmapCacheKey)
        {
            overlay.BitmapError = _bitmapError;
            return _cachedBitmap;
        }

        try
        {
            var bitmap = new BitmapImage();
            bitmap.BeginInit();
            bitmap.UriSource = new Uri(overlay.ResolvedImagePath, UriKind.Absolute);
            bitmap.CacheOption = BitmapCacheOption.OnLoad;
            bitmap.EndInit();
            if (bitmap.PixelWidth <= 0 || bitmap.PixelHeight <= 0)
                throw new InvalidOperationException("la imagen no tiene píxeles válidos");
            bitmap.Freeze();
            _cachedBitmap = bitmap;
            _bitmapError = null;
        }
        catch (Exception ex)
        {
            _cachedBitmap = null;
            _bitmapError = ex.Message;
        }

        _bitmapCacheKey = key;
        overlay.BitmapError = _bitmapError;
        return _cachedBitmap;
    }

    private (double MinX, double MaxX, double MinY, double MaxY) ImageWorldBounds(OverlayState overlay)
    {
        var bitmap = EnsureBitmap(overlay);
        var transform = overlay.Resolved!.ImageToWorld;
        var width = bitmap?.PixelWidth ?? 0;
        var height = bitmap?.PixelHeight ?? 0;
        var corners = new[]
        {
            transform.Apply(new TrackCoordinate(0, 0)),
            transform.Apply(new TrackCoordinate(width, 0)),
            transform.Apply(new TrackCoordinate(0, height)),
            transform.Apply(new TrackCoordinate(width, height))
        };
        return BoundsOf(corners);
    }

    private void AddReferenceImage(MapViewportTransform viewport, OverlayState overlay)
    {
        if (overlay.Resolved is null || EnsureBitmap(overlay) is not BitmapImage bitmap)
            return;

        // Compose ImageToWorld (similarity, mirror included) with the viewport:
        //   canvasX = OffsetX + (worldX - MinX) * Scale
        //   canvasY = ViewportHeight - OffsetY - (worldY - MinY) * Scale
        // The linear part is read off Apply() on the basis vectors, so the
        // mirror convention is honoured whatever sign arrangement it uses.
        var transform = overlay.Resolved.ImageToWorld;
        var origin = transform.Apply(new TrackCoordinate(0, 0));
        var xAxis = transform.Apply(new TrackCoordinate(1, 0));
        var yAxis = transform.Apply(new TrackCoordinate(0, 1));
        var matrix = new Matrix(
            viewport.Scale * (xAxis.X - origin.X),
            -viewport.Scale * (xAxis.Y - origin.Y),
            viewport.Scale * (yAxis.X - origin.X),
            -viewport.Scale * (yAxis.Y - origin.Y),
            viewport.OffsetX + (origin.X - viewport.MinX) * viewport.Scale,
            viewport.ViewportHeight - viewport.OffsetY - (origin.Y - viewport.MinY) * viewport.Scale);
        var matrixTransform = new MatrixTransform(matrix);
        matrixTransform.Freeze();

        var opacity = overlay.Resolved.Reference.Opacity;
        var image = new Image
        {
            Source = bitmap,
            Width = bitmap.PixelWidth,
            Height = bitmap.PixelHeight,
            Stretch = Stretch.Fill,
            Opacity = double.IsFinite(opacity) ? Math.Clamp(opacity, 0, 1) : 0.55,
            RenderTransform = matrixTransform,
            IsHitTestVisible = false
        };
        Canvas.SetLeft(image, 0);
        Canvas.SetTop(image, 0);
        MapCanvas.Children.Add(image);
    }

    private void AddOutline(MapViewportTransform viewport, IReadOnlyList<TrackCoordinate> points, bool closed)
    {
        if (points.Count < 2)
            return;

        Point ToCanvas(TrackCoordinate point)
        {
            var mapped = viewport.ToViewport(point);
            return new Point(mapped.X, mapped.Y);
        }

        var linePoints = new PointCollection(points.Select(ToCanvas));
        // The centerline is a closed loop; close it unless the data already repeats the start.
        if (closed && !points[^1].Equals(points[0]))
            linePoints.Add(ToCanvas(points[0]));

        MapCanvas.Children.Add(new Polyline
        {
            Stroke = MapLineBrush,
            StrokeThickness = 4,
            StrokeLineJoin = PenLineJoin.Round,
            Points = linePoints,
            IsHitTestVisible = false
        });
    }

    /// <summary>
    /// Honest labelling for the overlay: the image is a calibrated reference,
    /// the cars and the learned outline are the truth. Unresolved references
    /// surface their error instead of silently disappearing.
    /// </summary>
    private (string Mode, string Message) AppendOverlayInfo(
        string mode, string message, OverlayState overlay, bool modeAlreadyTagged = false)
    {
        if (overlay.Resolved is not null)
        {
            if (!ShowReferenceImage)
                return (mode, message);
            if (overlay.BitmapError is not null)
                return (mode, $"{message} No se pudo cargar la imagen original: {overlay.BitmapError}.");

            var rms = overlay.Resolved.RmsErrorMeters is double value && double.IsFinite(value)
                ? $", error RMS {value:0.#} m"
                : string.Empty;
            return (
                modeAlreadyTagged ? mode : $"{mode} · IMAGEN ORIGINAL CALIBRADA",
                $"{message} Imagen original calibrada ({overlay.Resolved.Method}{rms}); la imagen es referencia, coches y trazada son la verdad.");
        }

        if (overlay.Reference is not null)
            return (mode, $"{message} Imagen original no aplicada: {overlay.Error ?? "calibración insuficiente"}.");

        return (mode, message);
    }

    /// <summary>
    /// Moves the pooled markers; ellipses/labels are created once and reused,
    /// text/fill/tooltip are only touched when they actually change, and
    /// surplus markers are hidden instead of removed.
    /// </summary>
    private void UpdateMarkers(IReadOnlyList<CanvasMarker> markers)
    {
        while (_markerPool.Count < markers.Count)
        {
            var visual = new MarkerVisual();
            MarkerCanvas.Children.Add(visual.Ellipse);
            MarkerCanvas.Children.Add(visual.Label);
            _markerPool.Add(visual);
        }

        for (var index = 0; index < _markerPool.Count; index++)
        {
            var visual = _markerPool[index];
            if (index >= markers.Count)
            {
                if (visual.Ellipse.Visibility != Visibility.Collapsed)
                {
                    visual.Ellipse.Visibility = Visibility.Collapsed;
                    visual.Label.Visibility = Visibility.Collapsed;
                }

                continue;
            }

            var marker = markers[index];
            if (visual.Ellipse.Visibility != Visibility.Visible)
            {
                visual.Ellipse.Visibility = Visibility.Visible;
                visual.Label.Visibility = Visibility.Visible;
            }

            var size = marker.Car.IsPlayer ? 14d : 10d;
            if (visual.Size != size)
            {
                visual.Size = size;
                visual.Ellipse.Width = size;
                visual.Ellipse.Height = size;
            }

            var fill = GetCarBrush(marker.Car);
            if (!ReferenceEquals(visual.Fill, fill))
            {
                visual.Fill = fill;
                visual.Ellipse.Fill = fill;
            }

            var toolTip = $"{marker.Car.Driver.DisplayName} · {marker.Car.Driver.CarModel ?? "Coche no identificado"}";
            if (visual.ToolTipText != toolTip)
            {
                visual.ToolTipText = toolTip;
                visual.Ellipse.ToolTip = toolTip;
            }

            var labelText = marker.Car.OverallPosition?.ToString(CultureInfo.InvariantCulture)
                ?? marker.Car.RaceNumber?.ToString(CultureInfo.InvariantCulture)
                ?? (marker.Index + 1).ToString(CultureInfo.InvariantCulture);
            if (visual.LabelText != labelText)
            {
                visual.LabelText = labelText;
                visual.Label.Text = labelText;
            }

            Canvas.SetLeft(visual.Ellipse, marker.X - size / 2);
            Canvas.SetTop(visual.Ellipse, marker.Y - size / 2);
            Canvas.SetLeft(visual.Label, marker.X + 7);
            Canvas.SetTop(visual.Label, marker.Y - 7);
        }
    }

    private Brush GetCarBrush(CarTelemetry car)
    {
        if (!string.IsNullOrWhiteSpace(car.TeamColor))
        {
            if (_teamBrushes.TryGetValue(car.TeamColor, out var cached))
                return cached;

            try
            {
                if (ColorConverter.ConvertFromString(car.TeamColor) is Color color)
                {
                    var brush = new SolidColorBrush(color);
                    brush.Freeze();
                    _teamBrushes[car.TeamColor] = brush;
                    return brush;
                }
            }
            catch (FormatException)
            {
            }
        }

        return car.IsPlayer ? ConnectedBrush : RivalBrush;
    }

    private static (double X, double Y)? GetWorldPoint(CarTelemetry car)
    {
        var position = car.WorldPosition ?? car.Position;
        if (position is null)
            return null;

        return position.Kind switch
        {
            PositionKind.World3D when position.X.HasValue && position.Z.HasValue =>
                (position.X.Value, position.Z.Value),
            PositionKind.TrackLocal2D when position.X.HasValue && position.Y.HasValue =>
                (position.X.Value, position.Y.Value),
            _ => null
        };
    }

    private void SetMapLabels(string mode, string message, bool centered)
    {
        // MapMessage is an overlay outside both canvases, never part of the pool.
        var signature = $"{mode}|{message}|{centered}";
        if (signature == _lastMapLabelSignature)
            return;

        _lastMapLabelSignature = signature;
        MapModeLabel.Text = mode;
        MapMessage.Text = message;
        if (centered)
        {
            MapMessage.HorizontalAlignment = HorizontalAlignment.Center;
            MapMessage.VerticalAlignment = VerticalAlignment.Center;
            MapMessage.Margin = new Thickness(18);
        }
        else
        {
            MapMessage.HorizontalAlignment = HorizontalAlignment.Left;
            MapMessage.VerticalAlignment = VerticalAlignment.Top;
            MapMessage.Margin = new Thickness(10, 8, 0, 0);
        }

        MapMessage.Visibility = Visibility.Visible;
    }

    private void SetLayerControlsVisible(bool visible)
    {
        var visibility = visible ? Visibility.Visible : Visibility.Collapsed;
        if (ReferenceImageCheckBox.Visibility != visibility)
            ReferenceImageCheckBox.Visibility = visibility;
        if (OutlineCheckBox.Visibility != visibility)
            OutlineCheckBox.Visibility = visibility;
    }

    private void UpdateRelearnButtonState()
    {
        var enabled = _currentIdentity is { IsKnown: true } && _currentHasWorldPoints;
        if (RelearnButton.IsEnabled != enabled)
            RelearnButton.IsEnabled = enabled;
    }

    private void OnMapLayerToggled(object sender, RoutedEventArgs e)
    {
        _forceStaticRebuild = true;
        _lastRenderedSnapshotKey = null;
    }

    private void OnRelearnClicked(object sender, RoutedEventArgs e)
    {
        if (_currentIdentity is not { IsKnown: true } identity || !_currentHasWorldPoints)
            return;

        // Keep drawing the current outline; the recorder relearns in parallel
        // and the new outline only replaces it after a complete lap.
        _forceRelearnIdentityKey = identity.Key;
        _relearnSuppressedIdentityKey = null;
        _outlineRecorder.Reset();
        _lastRenderedSnapshotKey = null;
        if (!_isClosing)
            RefreshDashboard();
    }

    private sealed record MapPoint(CarTelemetry Car, int Index, double X, double Y);

    private readonly record struct CanvasMarker(CarTelemetry Car, int Index, double X, double Y);

    private sealed class MarkerVisual
    {
        public MarkerVisual()
        {
            Ellipse = new Ellipse
            {
                Width = 10,
                Height = 10,
                Fill = RivalBrush,
                Stroke = MarkerStrokeBrush,
                StrokeThickness = 1.5
            };
            Label = new TextBlock
            {
                Foreground = MarkerLabelBrush,
                FontSize = 9,
                FontWeight = FontWeights.SemiBold,
                IsHitTestVisible = false
            };
            Panel.SetZIndex(Ellipse, 1);
            Panel.SetZIndex(Label, 2);
        }

        public Ellipse Ellipse { get; }
        public TextBlock Label { get; }
        public string? LabelText { get; set; }
        public Brush? Fill { get; set; }
        public string? ToolTipText { get; set; }
        public double Size { get; set; } = 10;
    }

    private sealed class OverlayState
    {
        public static readonly OverlayState None = new(null, null, null, string.Empty, 0, "none");

        public OverlayState(
            TrackReferenceImage? reference,
            ResolvedReferenceOverlay? resolved,
            string? error,
            string resolvedImagePath,
            long imageMtimeTicks,
            string key)
        {
            Reference = reference;
            Resolved = resolved;
            Error = error;
            ResolvedImagePath = resolvedImagePath;
            ImageMtimeTicks = imageMtimeTicks;
            Key = key;
        }

        public TrackReferenceImage? Reference { get; }
        public ResolvedReferenceOverlay? Resolved { get; }
        public string? Error { get; }
        public string ResolvedImagePath { get; }
        public long ImageMtimeTicks { get; }
        public string Key { get; }
        public string? BitmapError { get; set; }
    }
}
