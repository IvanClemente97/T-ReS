using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Collections.ObjectModel;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using TReS.Adapters.EVO;
using TReS.Adapters.F1;
using TReS.Adapters.LMU;
using TReS.Adapters.Simulators;
using TReS.Domain;
using TReS.Diagnostics;
using TReS.Telemetry;
using TReS.TrackData;

namespace TReS.App;

public partial class MainWindow : Window
{
    private static readonly Brush WaitingBrush = FrozenBrush(245, 181, 68);
    private static readonly Brush ConnectedBrush = FrozenBrush(74, 222, 128);
    private static readonly Brush CyanBrush = FrozenBrush(45, 212, 255);
    private static readonly Brush GoldBrush = FrozenBrush(245, 181, 68);
    private static readonly Brush ErrorBrush = FrozenBrush(248, 113, 113);
    private static readonly Brush GreyBrush = FrozenBrush(157, 180, 204);
    private static readonly Brush MapLineBrush = FrozenBrush(45, 212, 255);
    private static readonly Brush MapGlowBrush = FrozenBrush(14, 74, 110);
    private static readonly Brush MarkerStrokeBrush = FrozenBrush(8, 12, 18);
    private static readonly Brush MarkerLabelBrush = FrozenBrush(224, 232, 240);
    private static readonly Brush RivalBrush = FrozenBrush(157, 180, 204);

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
    // One pooled row collection behind the single shared tower: TIMING
    // (normal and engineer), TELEMETRÍA and ESTRATEGIA all bind to it, so
    // the timetable is identical in every tab and updated once per refresh.
    private readonly ObservableCollection<EngineerRowViewModel> _towerRows = new();
    private readonly ObservableCollection<AdapterStatusRowViewModel> _adapterRows = new();

    // Screenshot mode (--screenshot <ruta.png>): synthetic demo snapshot,
    // clearly badged in the UI. Null in every normal start; adapters are
    // never started and nothing is persisted in this mode.
    private readonly string? _screenshotPath;
    private readonly string? _screenshotTab;
    private readonly string? _screenshotEngineer;
    private SessionSnapshot? _demoSnapshot;

    private string? _paceSignature;
    private IReadOnlyList<TimeSpan> _lastPaceHistory = Array.Empty<TimeSpan>();
    private readonly TelemetryCoordinator _coordinator;
    private readonly SyntheticTelemetryAdapter _syntheticAdapter = new();
    private readonly IReadOnlyList<ITelemetryAdapter> _adapters;
    private readonly TelemetryDiagnosticsCollector _diagnosticsCollector;
    private TrackDefinitionCatalog _trackCatalog;
    private readonly TrackOutlineRecorder _outlineRecorder = new();
    private readonly string _trackDirectory;
    private readonly Dictionary<string, Brush> _teamBrushes = new(StringComparer.OrdinalIgnoreCase);
    private readonly List<MarkerVisual> _markerPool = new();
    private readonly MapMarkerInterpolator _markerInterpolator = new();
    private IReadOnlyList<CanvasMarker> _targetMarkers = Array.Empty<CanvasMarker>();
    // Per-car class chip for the map (fill colour + "Hyper P2" label),
    // rebuilt per snapshot in UpdateMarkers, read per frame in
    // ApplyMarkers without allocations.
    private readonly Dictionary<string, (Brush Fill, string Label)> _markerClassInfo = new();
    private readonly List<MapMarkerInterpolator.Point> _pointBuffer = new();
    private readonly List<CanvasMarker> _markerBuffer = new();
    // Fast map path: once a usable track definition + viewport are on
    // screen, a new snapshot only moves markers. The full RenderMap
    // (catalog, overlay, bounds over the whole centerline, labels) runs
    // at most once a second to revalidate, not on every snapshot.
    private string? _fastMapIdentityKey;
    private TrackDefinition? _fastMapDefinition;
    private MapViewportTransform _fastMapViewport;
    private double _fastMapWidth;
    private double _fastMapHeight;
    private bool _fastMapShowImage;
    private bool _fastMapShowOutline;
    private DateTimeOffset _fastMapValidUntilUtc = DateTimeOffset.MinValue;
    // Visible perf diagnostics: render fps, snapshots/s, UI frame cost.
    private int _perfFrames;
    private int _perfSnapshots;
    private double _perfFrameMilliseconds;
    private DateTimeOffset _perfWindowStartUtc = DateTimeOffset.UtcNow;
    private static readonly System.Diagnostics.Stopwatch RenderClock = System.Diagnostics.Stopwatch.StartNew();

    private bool _isClosing;
    private bool _renderingSubscribed;
    private DateTimeOffset _lastAdapterRefreshUtc = DateTimeOffset.MinValue;
    private DateTimeOffset _lastClassificationRefreshUtc = DateTimeOffset.MinValue;
    private DateTimeOffset _lastSessionLabelRefreshUtc = DateTimeOffset.MinValue;
    private string _lastSessionIdentityKey = string.Empty;

    // Retained-session lifecycle: pausing (ESC), finishing or closing the
    // game freezes the last snapshot for review instead of blanking the
    // dashboard; "Cerrar carrera" clears it and a new session resets it.
    private readonly RetainedSessionTracker _sessionTracker = new();

    // History recording: local Node.js + SQLite sidecar, fed with live
    // snapshots only (never retained/demo). Failures surface as a status
    // text and never block the live reader.
    private readonly HistoryClient _historyClient = new();
    private readonly HistoryRecorder _historyRecorder;
    private readonly List<string> _pendingEngineerNotes = new();
    private SessionRetentionState _retentionState = SessionRetentionState.Waiting;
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
        (_screenshotPath, _screenshotTab, _screenshotEngineer, var screenshotSize) = ParseScreenshotArgs(Environment.GetCommandLineArgs());
        if (screenshotSize is { } captureSize)
        {
            Width = captureSize.Width;
            Height = captureSize.Height;
        }
        _settings = TelemetryAppSettings.Load(out var settingsError);
        _adapters = CreateAdapters(_settings, _syntheticAdapter);
        _coordinator = new TelemetryCoordinator(
            _adapters,
            TimeSpan.FromMilliseconds(16),
            TimeSpan.FromSeconds(2));
        _diagnosticsCollector = new TelemetryDiagnosticsCollector(_coordinator, _adapters);
        _trackDirectory = System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "T-ReS-MS", "tracks");
        _trackCatalog = TrackDefinitionCatalog.Load(_trackDirectory);
        MainTower.RowsSource = _towerRows;
        EngineerTower.RowsSource = _towerRows;
        StrategyTower.RowsSource = _towerRows;
        AdapterStatusItems.ItemsSource = _adapterRows;
        AdapterDetailItems.ItemsSource = _adapterRows;
        SessionAdapterItems.ItemsSource = _adapterRows;
        _historyRecorder = new HistoryRecorder(_historyClient);
        HistoryPanel.Attach(_historyClient);
        HistoryMaxSessionsBox.Text = _settings.HistoryMaxSessions.ToString(CultureInfo.InvariantCulture);
        HistoryMaxMegabytesBox.Text = _settings.HistoryMaxMegabytes.ToString(CultureInfo.InvariantCulture);
        InitializeEngineer();

        MapCanvas.SizeChanged += (_, _) =>
        {
            // A resize changes the viewport: repaint even without new telemetry.
            _forceStaticRebuild = true;
            _fastMapIdentityKey = null;
            _lastRenderedSnapshotKey = null;
        };
        PaceCanvas.SizeChanged += (_, _) =>
        {
            _paceSignature = null;
            DrawPace(_lastPaceHistory);
        };
        Loaded += OnLoaded;
        Closing += OnClosing;
        var hint = BuildConfigurationHint(_settings, settingsError);
        ConfigHintLabel.Text = hint;
        ConfigHintLabel.ToolTip = hint;
        ListeningLabel.Text = ListeningText();

        if (_screenshotPath is not null)
        {
            if (_screenshotEngineer is not null)
            {
                // Engineer screenshot variants: engineer on, voice stays off.
                _engineerEnabled = true;
                EngineerToggle.IsChecked = true;
                UpdateEngineerVisibility();
            }

            _demoSnapshot = BuildDemoSnapshot();
            if (_screenshotTab == "historial")
                HistoryPanel.LoadDemoData();
            DemoBadge.Visibility = Visibility.Visible;
            Title = "T-ReS MS — captura con datos de ejemplo";
        }

        SetTab(_screenshotTab ?? "timing", refresh: false);
    }

    private static Brush FrozenBrush(byte red, byte green, byte blue)
    {
        var brush = new SolidColorBrush(Color.FromRgb(red, green, blue));
        brush.Freeze();
        return brush;
    }

    private static IReadOnlyList<ITelemetryAdapter> CreateAdapters(
        TelemetryAppSettings settings, SyntheticTelemetryAdapter syntheticAdapter)
    {
        var adapters = new List<ITelemetryAdapter>
        {
            // Integrated synthetic mode (EPIC-5): registered but idle until
            // started from Ajustes; its snapshots are marked IsSynthetic.
            syntheticAdapter,
            new LmuTelemetryAdapter(settings.LmuPort),
            new AccTelemetryAdapter(
                settings.AccHost,
                settings.AccPort,
                settings.AccDisplayName,
                settings.AccConnectionPassword,
                settings.AccCommandPassword,
                settings.AccRealtimeIntervalMilliseconds),
            new F1UdpTelemetryAdapter(settings.F1Port),
            new Ac1TelemetryAdapter(settings.Ac1SnapshotPath, settings.CspPort),
            new EvoSharedMemoryTelemetryAdapter(serverLogPath: settings.EvoServerLogPath),
            new Rf2TelemetryAdapter(),
            new Ams2TelemetryAdapter()
        };

        return adapters;
    }

    private async void OnLoaded(object sender, RoutedEventArgs e)
    {
        if (_demoSnapshot is not null)
        {
            // Screenshot mode: render the demo snapshot once and exit.
            // Adapters/coordinator are never started.
            RefreshDashboard();
            _ = Dispatcher.BeginInvoke(
                new Action(CaptureScreenshotAndExit),
                System.Windows.Threading.DispatcherPriority.ContextIdle);
            return;
        }

        if (!_renderingSubscribed)
        {
            // Synchronised to the display refresh instead of a 33 ms timer:
            // typically 60 Hz, and frames without a newer snapshot are skipped.
            CompositionTarget.Rendering += OnRendering;
            _renderingSubscribed = true;
        }

        _ = Task.Run(async () =>
        {
            await _historyClient.EnsureStartedAsync();
            await _historyClient.ApplyRetentionAsync(
                _settings.HistoryMaxSessions,
                (long)_settings.HistoryMaxMegabytes * 1024 * 1024);
        });
        try
        {
            await _coordinator.StartAsync();
        }
        catch (Exception ex)
        {
            ConnectionLabel.Text = $"ERROR DE INICIO: {ex.Message}";
            ConnectionLabel.Foreground = ErrorBrush;
            LiveDot.Fill = ErrorBrush;
        }

        RefreshDashboard();
    }

    private void OnRendering(object? sender, EventArgs e)
    {
        if (_isClosing)
            return;
        var started = System.Diagnostics.Stopwatch.GetTimestamp();
        RefreshDashboard();
        _perfFrames++;
        _perfFrameMilliseconds +=
            System.Diagnostics.Stopwatch.GetElapsedTime(started).TotalMilliseconds;
        UpdatePerfDiagnostics();
    }

    private void UpdatePerfDiagnostics()
    {
        var now = DateTimeOffset.UtcNow;
        var elapsed = (now - _perfWindowStartUtc).TotalSeconds;
        if (elapsed < 1)
            return;
        var fps = _perfFrames / elapsed;
        var snapshots = _perfSnapshots / elapsed;
        var frameMs = _perfFrames == 0 ? 0 : _perfFrameMilliseconds / _perfFrames;
        PerfLabel.Text = $"{fps:0} fps";
        PerfSettingsLabel.Text =
            $"Mapa: {fps:0} fotogramas/s · datos nuevos {snapshots:0}/s · " +
            $"coste medio de fotograma en la interfaz {frameMs:0.0} ms. " +
            "Si los fotogramas bajan de 50 con datos a 60/s, manda captura de esta línea.";
        _perfFrames = 0;
        _perfSnapshots = 0;
        _perfFrameMilliseconds = 0;
        _perfWindowStartUtc = now;
    }

    private async void OnClosing(object? sender, CancelEventArgs e)
    {
        if (_demoSnapshot is not null || _isClosing)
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

        try
        {
            await _historyRecorder.ShutdownAsync();
        }
        catch
        {
            // History shutdown never blocks closing the app.
        }

        _historyClient.Dispose();
        _voiceService?.Dispose();
        Closing -= OnClosing;
        Close();
    }

    private bool ShowReferenceImage => ReferenceImageCheckBox.IsChecked == true;
    private bool ShowOutline => OutlineCheckBox.IsChecked == true;

    private void RefreshDashboard()
    {
        var now = DateTimeOffset.UtcNow;
        var snapshots = _coordinator.GetLatestSnapshots();
        // While the synthetic mode runs it wins on screen (with its banner)
        // so a test is never confused with the real session behind it.
        var fresh = _demoSnapshot
            ?? snapshots.FirstOrDefault(snapshot => snapshot.IsSynthetic)
            ?? SelectSnapshot(snapshots, _settings.PreferredSimulator);
        var syntheticVisible = fresh is { IsSynthetic: true } || _syntheticAdapter.IsRunning
            ? Visibility.Visible : Visibility.Collapsed;
        if (SyntheticBadge.Visibility != syntheticVisible)
            SyntheticBadge.Visibility = syntheticVisible;
        var view = _demoSnapshot is not null
            ? new RetainedSessionView(fresh, SessionRetentionState.Live, TimeSpan.Zero, false)
            : _sessionTracker.Observe(fresh, now);
        var active = view.Snapshot;
        _retentionState = view.State;
        if (_demoSnapshot is null && fresh is not null && !fresh.IsSynthetic &&
            view.State == SessionRetentionState.Live)
        {
            string[] notes;
            lock (_pendingEngineerNotes)
            {
                notes = _pendingEngineerNotes.ToArray();
                _pendingEngineerNotes.Clear();
            }

            _historyRecorder.Observe(fresh, notes);
        }
        if (CloseRaceButton.IsEnabled != (active is not null))
            CloseRaceButton.IsEnabled = active is not null;
        if (view.SessionChanged)
        {
            // New race/session: never mix the previous one's pace or labels.
            _paceSignature = null;
            _lastPaceHistory = Array.Empty<TimeSpan>();
            _lastSessionIdentityKey = string.Empty;
            _forceStaticRebuild = true;
            _fastMapIdentityKey = null;
            _setupChanges.Reset();
            _voiceEvents.Reset();
        }
        RefreshAdapterStatuses();

        if (active is null)
        {
            if (_lastSessionIdentityKey != "none")
            {
                _lastSessionIdentityKey = "none";
                _lastSessionLabelRefreshUtc = now;
                ConnectionLabel.Text = "ESPERANDO";
                ConnectionLabel.Foreground = WaitingBrush;
                LiveDot.Fill = WaitingBrush;
                SessionSummaryLabel.Text = "Sin telemetría · escuchando simuladores";
                PlayerLapLabel.Text = "VUELTA —";
                SessionClockLabel.Text = "—";
                SetTowerEmptyState();
                SessionDetailLabel.Text =
                    $"Sin telemetría todavía.\n\n{ListeningText()}\n\n" +
                    "En cuanto un simulador envíe datos válidos, la sesión aparecerá aquí.";
                UpdatePlayerPanel(null);
            }

            if (_towerRows.Count > 0 && now - _lastClassificationRefreshUtc >= ClassificationRefreshInterval)
            {
                _lastClassificationRefreshUtc = now;
                UpdateTower(null, retained: false);
            }

            _currentIdentity = null;
            _currentHasWorldPoints = false;
            UpdateRelearnButtonState();
            SetLayerControlsVisible(false);
            _lastRenderedSnapshotKey = null;
            RenderEmptyMap(
                $"La aplicación está escuchando. Esperando datos válidos del simulador.\n{ListeningText()}");
            UpdateEngineer(null, retained: false, now);
            SpotterPanel.Observe(null, retained: false, now, uiVisible: _currentTab == "spotter");
            return;
        }

        // Map first, at full refresh rate, but only when the snapshot (or the
        // canvas size / visible layers) actually changed: repainting identical
        // data at 60 Hz would just burn CPU.
        var snapshotKey =
            $"{active.SimulatorId}|{active.SourceTimestamp.UtcTicks}|{active.TrackId}|{active.TrackLayout}" +
            $"|{MapCanvas.ActualWidth:0}x{MapCanvas.ActualHeight:0}|img:{ShowReferenceImage}|outline:{ShowOutline}";
        // Advance FIRST, every display frame, then ingest the newest
        // snapshot. The old order (ingest on every snapshot, advance only
        // when the snapshot had not changed) reset the interpolation
        // segment at fraction 0 on almost every frame when data arrives
        // at poll rate (~60 Hz LMU native): markers only moved on the
        // beat between poll and display, the 10-15 fps Ivan saw.
        // Only the visible tab updates its UI. Hidden panels keep the
        // shared snapshot and catch up on entry (SetTab forces a
        // refresh); recording/engineer trace/spotter voice continue.
        var mapVisible = _currentTab is "timing" or "mapa" &&
                         !(_engineerEnabled && _currentTab == "timing") &&
                         _currentTab != "telemetria";
        if (mapVisible)
            AdvanceMarkerInterpolation();
        if (mapVisible && snapshotKey != _lastRenderedSnapshotKey)
        {
            _lastRenderedSnapshotKey = snapshotKey;
            _perfSnapshots++;
            RenderMap(active);
        }

        var sessionIdentityKey =
            $"{active.SimulatorId}|{active.TrackId}|{active.TrackName}|{active.TrackLayout}" +
            $"|{active.Phase}|{active.Cars.Count}|{active.IsProvisional}|{view.State}|{(int)view.RetainedFor.TotalSeconds}";
        if (sessionIdentityKey != _lastSessionIdentityKey ||
            now - _lastSessionLabelRefreshUtc >= SessionLabelRefreshInterval)
        {
            _lastSessionIdentityKey = sessionIdentityKey;
            _lastSessionLabelRefreshUtc = now;
            var retained = view.State == SessionRetentionState.Retained;
            ConnectionLabel.Text = retained
                ? active.Phase == SessionPhase.Finished
                    ? "SESIÓN FINALIZADA · REVISIÓN"
                    : $"PAUSADO · DATOS RETENIDOS HACE {FormatRetainedAge(view.RetainedFor)}"
                : "LIVE";
            ConnectionLabel.Foreground = retained ? WaitingBrush : ConnectedBrush;
            LiveDot.Fill = retained ? WaitingBrush : ConnectedBrush;
            var track = _trackCatalog.TryGet(active.SimulatorId, active.TrackId, active.TrackName, active.TrackLayout, out var trackDefinition) && trackDefinition is not null
                ? string.IsNullOrWhiteSpace(trackDefinition.Layout) ? trackDefinition.DisplayName : $"{trackDefinition.DisplayName} · {trackDefinition.Layout}"
                : BuildTrackLabel(active);
            SessionSummaryLabel.Text =
                $"{SimulatorDisplayName(active.SimulatorId)} · {track} · {FormatPhase(active.Phase)} · {active.Cars.Count} pilotos";
            SessionClockLabel.Text = FormatSessionClock(active);
            PlayerLapLabel.Text = FormatPlayerLap(active);
            if (_currentTab == "sesion")
                SessionDetailLabel.Text = BuildSessionDetail(active, track);
        }

        if (now - _lastClassificationRefreshUtc >= ClassificationRefreshInterval)
        {
            _lastClassificationRefreshUtc = now;
            // Tower only where it is on screen; TU COCHE only in
            // TIMING/TELEMETRÍA. In HISTORIAL/SETUP/SPOTTER/SESIÓN/
            // AJUSTES both were rebuilt at 10 Hz for nobody.
            if (_currentTab is "timing" or "telemetria" or "estrategia")
                UpdateTower(active, view.State == SessionRetentionState.Retained);
            if (_currentTab is "timing" or "telemetria")
                UpdatePlayerPanel(active);
        }

        // Engineer text/voice at most 4 Hz, independent of the 60 Hz map.
        UpdateEngineer(active, view.State == SessionRetentionState.Retained, now);
        SpotterPanel.Observe(active, view.State == SessionRetentionState.Retained, now, uiVisible: _currentTab == "spotter");
    }

    private static string FormatRetainedAge(TimeSpan age) =>
        age.TotalMinutes >= 1
            ? $"{(int)age.TotalMinutes} min {age.Seconds:00} s"
            : $"{Math.Max(0, (int)age.TotalSeconds)} s";

    private async void OnHistoryRetentionSaveClicked(object sender, RoutedEventArgs e)
    {
        if (!int.TryParse(HistoryMaxSessionsBox.Text, out var maxSessions) ||
            !int.TryParse(HistoryMaxMegabytesBox.Text, out var maxMegabytes))
        {
            HistorySettingsLabel.Text = "Retención no guardada: escribe números enteros de sesiones y MB.";
            return;
        }

        var error = TelemetryAppSettings.SaveHistoryPreferences(maxSessions, maxMegabytes);
        HistorySettingsLabel.Text = error is null
            ? $"Retención guardada: últimas {Math.Clamp(maxSessions, 1, 1000)} sesiones o " +
              $"{Math.Clamp(maxMegabytes, 16, 102400)} MB. Las favoritas no se borran. " +
              $"Base de datos: {HistoryClient.DatabasePath}"
            : $"No se pudo guardar la retención: {error}";
        if (error is null)
            await _historyClient.ApplyRetentionAsync(
                Math.Clamp(maxSessions, 1, 1000),
                (long)Math.Clamp(maxMegabytes, 16, 102400) * 1024 * 1024);
    }

    internal void QueueEngineerNote(string note)
    {
        lock (_pendingEngineerNotes)
        {
            if (_pendingEngineerNotes.Count < 50)
                _pendingEngineerNotes.Add(note);
        }
    }

    private void OnLmuCheckClicked(object sender, RoutedEventArgs e)
    {
        var diagnosis = _adapters.OfType<LmuTelemetryAdapter>().FirstOrDefault()?.DetailDiagnostics
            ?? "LMU: adaptador no creado.";
        LmuCheckLabel.Text = diagnosis + "\n" + LmuPluginCheck.Run();
    }

    private void OnLmuCopyConfigClicked(object sender, RoutedEventArgs e)
    {
        Clipboard.SetText(LmuPluginCheck.RecommendedSnippet);
        LmuCheckLabel.Text = "Configuración copiada: pégala en UserData\\player\\CustomPluginVariables.JSON " +
                             "dentro de las llaves principales y reinicia LMU. T-ReS no modifica el juego.";
    }

    private void OnSyntheticStartClicked(object sender, RoutedEventArgs e)
    {
        var scenario = Enum.TryParse<SyntheticScenario>(
            (SyntheticScenarioCombo.SelectedItem as ComboBoxItem)?.Tag as string, out var parsed)
            ? parsed : SyntheticScenario.Race;
        var simulator = (SyntheticSimulatorCombo.SelectedItem as ComboBoxItem)?.Tag as string ?? "F1";
        _syntheticAdapter.StartScenario(new SyntheticOptions(simulator, scenario));
        SyntheticStartButton.IsEnabled = false;
        SyntheticStopButton.IsEnabled = true;
        SyntheticStatusLabel.Text =
            $"Modo sintético en marcha: {scenario} ({simulator}). Datos falsos; no se graba en el historial.";
        _lastSessionIdentityKey = string.Empty;
        RefreshDashboard();
    }

    private void OnSyntheticStopClicked(object sender, RoutedEventArgs e)
    {
        _syntheticAdapter.StopScenario();
        SyntheticStartButton.IsEnabled = true;
        SyntheticStopButton.IsEnabled = false;
        SyntheticStatusLabel.Text = "Modo sintético detenido.";
        RefreshDashboard();
    }

    private void OnCloseRaceClicked(object sender, RoutedEventArgs e)
    {
        if (!_sessionTracker.HasData)
            return;

        var answer = MessageBox.Show(
            this,
            "Se borrará la telemetría de la carrera actual y la aplicación volverá a esperar datos.\n\n¿Cerrar la carrera?",
            "Cerrar carrera",
            MessageBoxButton.YesNo,
            MessageBoxImage.Question);
        if (answer != MessageBoxResult.Yes)
            return;

        _historyRecorder.CloseAndSuppress();
        _sessionTracker.Close();
        _retentionState = SessionRetentionState.Waiting;
        _lastSessionIdentityKey = string.Empty;
        _lastRenderedSnapshotKey = null;
        _paceSignature = null;
        _lastPaceHistory = Array.Empty<TimeSpan>();
        RefreshDashboard();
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

    private TowerControl[] AllTowers => new[] { MainTower, EngineerTower, StrategyTower };

    private void SetTowerEmptyState()
    {
        foreach (var tower in AllTowers)
        {
            tower.Title = "▤  TOWER · ESPERANDO";
            tower.MainHeader = "Gap líder";
            tower.SecondaryHeader = "Intervalo";
            tower.Footer = "0 pilotos en pista";
            tower.Note = string.Empty;
            tower.EmptyText = "Esperando telemetría…";
            tower.EmptyVisible = true;
            tower.SetUpdatedState("ESPERANDO", live: false);
        }

        StrategyPlayerLabel.Text = "Sin telemetría todavía.";
    }

    /// <summary>
    /// Fills the single shared tower (TIMING normal/ingeniero, TELEMETRÍA
    /// and ESTRATEGIA bind to the same rows) at the classification
    /// cadence. Columns follow the session automatically: race shows
    /// Gap líder/Intervalo, qualifying/practice Mejor vuelta/Gap pole,
    /// always with S1/S2/S3 coloured purple/green/yellow. Missing data
    /// stays «—»; nothing is invented for other simulators.
    /// </summary>
    private void UpdateTower(SessionSnapshot? snapshot, bool retained)
    {
        if (snapshot is null)
        {
            _towerRows.Clear();
            SetTowerEmptyState();
            return;
        }

        var layout = EngineerLayoutSelector.Select(snapshot.Phase);
        var report = EngineerSectorAnalyzer.Analyze(snapshot);
        // Multiclass (LMU/AMS2/rF2/ACC): group by the real vehicle class
        // each adapter reports, chip + legend; monoclass stays as before.
        var categorised = MulticlassTower.Categorise(snapshot.Cars);
        // One distinct colour per class in this session (legend order):
        // Hyper red, LMP2 blue, GTE/LMGT3 green, never two alike.
        var classColors = MulticlassTower.AssignClassColors(categorised.Classes);
        var sorted = categorised.Entries.Select(entry => entry.Car).ToArray();

        while (_towerRows.Count < sorted.Length)
            _towerRows.Add(new EngineerRowViewModel());
        while (_towerRows.Count > sorted.Length)
            _towerRows.RemoveAt(_towerRows.Count - 1);

        // Rows stretch over the visible tower's height; the three
        // instances share the window height, so any measured one works.
        var viewportHeight = AllTowers
            .Select(tower => tower.RowsViewportHeight)
            .DefaultIfEmpty(0)
            .Max();
        var rowHeight = sorted.Length == 0 || viewportHeight <= 0
            ? 38
            : Math.Clamp(viewportHeight / sorted.Length, 30, 52);
        var cut = report.EliminationCutPosition;

        for (var index = 0; index < sorted.Length; index++)
        {
            var car = sorted[index];
            var row = _towerRows[index];
            row.Position = car.OverallPosition?.ToString(CultureInfo.InvariantCulture) ?? "—";
            row.RaceNumber = car.RaceNumber?.ToString(CultureInfo.InvariantCulture) ?? "—";
            row.DriverCode = DriverCode(car.Driver.DisplayName);
            row.Driver = car.Driver.DisplayName.ToUpperInvariant();
            row.RowHeight = rowHeight;
            row.IsPlayer = car.IsPlayer;
            row.TeamBrush = GetTeamBarBrush(car);
            var entry = categorised.Entries[index];
            row.ClassLabel = entry.ClassName is null
                ? "—"
                : MulticlassTower.ShortLabel(entry.ClassName) +
                  (entry.ClassPosition is int classPos ? $" P{classPos}" : string.Empty);
            row.ClassBrush = ClassChipBrush(entry.ClassName, classColors);
            row.IsFirstOfClass = entry.IsFirstOfClass;
            row.ShowCutLine = cut is int cutPosition &&
                              car.OverallPosition == cutPosition + 1;
            if (layout == EngineerLayout.Race)
            {
                row.Main = FormatLeaderGap(car);
                row.Secondary = car.OverallPosition == 1 ? "—" : FormatIntervalGap(car);
            }
            else
            {
                row.Main = FormatLapTime(car.BestLap);
                row.Secondary = car.OverallPosition == 1 ? "—" : FormatLeaderGap(car);
            }

            // ISI/LMU best-sector fields cannot yield a real best S3 (they
            // are cumulative bests from different laps), so the tower shows
            // the last completed lap sectors — S1/S2/S3 all real and summing
            // to the last lap — falling back to best sectors before lap 1.
            row.Sector1 = FormatSector(car.Sector1Time ?? car.BestSector1Time);
            row.Sector2 = FormatSector(car.Sector2Time ?? car.BestSector2Time);
            row.Sector3 = FormatSector(car.Sector3Time ?? car.BestSector3Time);
            row.Sector1Brush = SectorBrush(EngineerSectorAnalyzer.ColourForValue(
                car, 1, car.Sector1Time ?? car.BestSector1Time, report));
            row.Sector2Brush = SectorBrush(EngineerSectorAnalyzer.ColourForValue(
                car, 2, car.Sector2Time ?? car.BestSector2Time, report));
            row.Sector3Brush = SectorBrush(EngineerSectorAnalyzer.ColourForValue(
                car, 3, car.Sector3Time ?? car.BestSector3Time, report));
            // Strategy-only columns (hidden outside ESTRATEGIA).
            row.TyreCompound = string.IsNullOrWhiteSpace(car.TyreCompound) ? "—" : car.TyreCompound;
            row.TyreAge = car.TyreAgeLaps is int age
                ? age == 1 ? "1 vuelta" : $"{age} vueltas"
                : "—";
            row.PitStops = car.PitStops?.ToString(CultureInfo.InvariantCulture) ?? "—";
            row.LastLap = FormatLapTime(car.LastLap);
        }

        var detail = snapshot.SessionDetail;
        var title = layout switch
        {
            EngineerLayout.Qualifying => $"▤  TOWER · CLASIFICACIÓN{(detail is null ? string.Empty : $" {detail}")}",
            EngineerLayout.Race => "▤  TOWER · CARRERA",
            EngineerLayout.Practice => $"▤  TOWER · PRÁCTICA{(detail is null ? string.Empty : $" · {detail}")}",
            _ => $"▤  TOWER · {FormatPhase(snapshot.Phase).ToUpperInvariant()}"
        };
        var note = cut is int cutNote
            ? $"CORTE P{cutNote}"
            : snapshot.IsProvisional ? "CLASIFICACIÓN PROVISIONAL" : string.Empty;
        foreach (var tower in AllTowers)
        {
            tower.Title = title;
            tower.MainHeader = layout == EngineerLayout.Race ? "Gap líder" : "Mejor vuelta";
            tower.SecondaryHeader = layout == EngineerLayout.Race ? "Intervalo" : "Gap pole";
            tower.Footer = $"● {detail ?? FormatPhase(snapshot.Phase)} · {snapshot.Cars.Count} pilotos en pista";
            tower.Note = note;
            tower.ShowClassColumn = categorised.IsMulticlass;
            tower.ClassLegend = categorised.IsMulticlass
                ? "Clases: " + string.Join(" · ", categorised.Classes)
                : string.Empty;
            tower.EmptyVisible = sorted.Length == 0;
            tower.SetUpdatedState(retained ? "RETENIDO" : "ACTUALIZADO", live: !retained);
        }

        var player = snapshot.Cars.FirstOrDefault(car => car.IsPlayer);
        StrategyPlayerLabel.Text = player is null
            ? "Sin coche del jugador en la sesión."
            : $"Posición: {(player.OverallPosition is int pos ? $"P{pos}" : "—")}\n" +
              $"Neumático: {(string.IsNullOrWhiteSpace(player.TyreCompound) ? "—" : player.TyreCompound)}" +
              (player.TyreAgeLaps is int playerAge
                  ? $" · {(playerAge == 1 ? "1 vuelta" : $"{playerAge} vueltas")}"
                  : string.Empty) + "\n" +
              $"Paradas: {player.PitStops?.ToString(CultureInfo.InvariantCulture) ?? "—"}\n" +
              $"Gap líder: {FormatLeaderGap(player)} · Intervalo: {FormatIntervalGap(player)}\n" +
              $"Última: {FormatLapTime(player.LastLap)} · Mejor: {FormatLapTime(player.BestLap)}";
    }

    private static string SimulatorDisplayName(string simulatorId) => simulatorId.ToLowerInvariant() switch
    {
        "f1" => "F1",
        "lmu" => "LMU",
        "acc" => "ACC",
        "assetto_corsa_2014" => "AC1",
        "assetto_corsa_evo" => "EVO",
        "rf2" => "rF2",
        "ams2" => "AMS2",
        _ => simulatorId.ToUpperInvariant()
    };

    private static string FormatPhase(SessionPhase phase) => phase switch
    {
        SessionPhase.Race => "Carrera",
        SessionPhase.Qualifying => "Clasificación",
        SessionPhase.Practice => "Entrenamiento",
        SessionPhase.TimeAttack => "Contrarreloj",
        SessionPhase.Unknown => "Sesión desconocida",
        _ => phase.ToString()
    };

    private static string FormatClock(TimeSpan? time)
    {
        if (time is null)
            return "—";
        var value = time.Value < TimeSpan.Zero ? TimeSpan.Zero : time.Value;
        return value.TotalHours >= 1
            ? $"{(int)value.TotalHours}:{value.Minutes:00}:{value.Seconds:00}"
            : $"{value.Minutes:00}:{value.Seconds:00}";
    }

    private static string FormatSessionClock(SessionSnapshot snapshot)
    {
        if (snapshot.SessionElapsed is not null)
            return FormatClock(snapshot.SessionElapsed);
        // Only remaining time known: show it as a countdown, never as elapsed.
        return snapshot.SessionTimeRemaining is not null
            ? $"-{FormatClock(snapshot.SessionTimeRemaining)}"
            : "—";
    }

    private static string FormatPlayerLap(SessionSnapshot snapshot)
    {
        var player = snapshot.Cars.FirstOrDefault(car => car.IsPlayer);
        if (player?.CompletedLaps is not int completed)
            return "VUELTA —";
        var current = completed + 1;
        // Total laps only means something in a race; in practice the game
        // reports a lap count that produced nonsense like "VUELTA 7/7".
        if (snapshot.Phase == SessionPhase.Race &&
            snapshot.TotalLaps is int total && total > 0)
            return $"VUELTA {Math.Min(current, total)}/{total}";
        return $"VUELTA {current}";
    }

    private string BuildSessionDetail(SessionSnapshot snapshot, string track)
    {
        var lines = new List<string>
        {
            $"Simulador: {SimulatorDisplayName(snapshot.SimulatorId)}",
            $"Circuito: {track}",
            $"Sesión: {FormatPhase(snapshot.Phase)}",
            $"Participantes: {snapshot.Cars.Count}",
            $"Vueltas totales: {(snapshot.TotalLaps is int total ? total.ToString(CultureInfo.InvariantCulture) : "—")}",
            $"Tiempo transcurrido: {FormatClock(snapshot.SessionElapsed)}",
            $"Tiempo restante: {FormatClock(snapshot.SessionTimeRemaining)}",
            $"Clasificación provisional: {(snapshot.IsProvisional ? "sí" : "no")}",
            $"Último snapshot: {snapshot.SourceTimestamp.ToLocalTime():HH:mm:ss}"
        };
        if (_demoSnapshot is not null)
            lines.Add("Datos de ejemplo para captura; no es una sesión real.");
        return string.Join("\n", lines);
    }

    /// <summary>What the app is listening on, for the intentional empty state.</summary>
    private string ListeningText()
    {
        var ac1 = string.IsNullOrWhiteSpace(_settings.Ac1SnapshotPath)
            ? "AC1 puente JSON (sin configurar)"
            : "AC1 puente JSON";
        return $"Escuchando: LMU UDP {_settings.LmuPort} · ACC {_settings.AccHost}:{_settings.AccPort} · " +
               $"F1 UDP {_settings.F1Port} · {ac1} · EVO memoria compartida.";
    }

    // --- Tabs: MAPA / TELEMETRÍA reuse the main panels, the rest are real
    // views over the same data. No dead tabs. ---
    private void OnTabClicked(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: string tab })
            SetTab(tab, refresh: true);
    }

    private void SetTab(string tab, bool refresh)
    {
        _currentTab = tab;
        var mainVisible = tab is "timing" or "mapa" or "telemetria";
        MainPanelsGrid.Visibility = mainVisible ? Visibility.Visible : Visibility.Collapsed;
        StrategyPanel.Visibility = tab == "estrategia" ? Visibility.Visible : Visibility.Collapsed;
        HistoryPanel.Visibility = tab == "historial" ? Visibility.Visible : Visibility.Collapsed;
        SetupPanel.Visibility = tab == "setup" ? Visibility.Visible : Visibility.Collapsed;
        SpotterPanel.Visibility = tab == "spotter" ? Visibility.Visible : Visibility.Collapsed;
        if (tab == "setup")
            RefreshSetupLibraryLabel();
        if (tab == "historial" && refresh && _demoSnapshot is null)
            _ = HistoryPanel.RefreshAsync();
        SessionPanel.Visibility = tab == "sesion" ? Visibility.Visible : Visibility.Collapsed;
        SettingsPanel.Visibility = tab == "ajustes" ? Visibility.Visible : Visibility.Collapsed;

        MainTower.Visibility = tab == "mapa" ? Visibility.Collapsed : Visibility.Visible;
        MapPanel.Visibility = tab == "telemetria" ? Visibility.Collapsed : Visibility.Visible;
        PlayerPanel.Visibility = tab == "mapa" ? Visibility.Collapsed : Visibility.Visible;

        switch (tab)
        {
            case "mapa":
                SetColumns(0, 0, 0, 1, 340, 0, 0, 0);
                break;
            case "telemetria":
                SetColumns(1.35, 430, 0, 0, 0, 8, 1.2, 280);
                break;
            default:
                SetColumns(1.45, 430, 8, 1.35, 340, 8, 0.9, 280);
                break;
        }

        foreach (var (button, name) in new[]
                 {
                     (TabTiming, "timing"), (TabMap, "mapa"), (TabTelemetry, "telemetria"),
                     (TabStrategy, "estrategia"), (TabHistory, "historial"),
                     (TabSetup, "setup"), (TabSpotter, "spotter"),
                     (TabSession, "sesion"), (TabSettings, "ajustes")
                 })
        {
            var activeTab = name == tab;
            button.Foreground = activeTab ? CyanBrush : GreyBrush;
            button.BorderBrush = activeTab ? CyanBrush : Brushes.Transparent;
            button.Background = activeTab
                ? new SolidColorBrush(Color.FromRgb(0x0B, 0x35, 0x52))
                : Brushes.Transparent;
        }

        // Engineer mode replaces TIMING automatically; other tabs unchanged.
        // SETUP works with the engineer off too, so force its next refresh
        // past the 4 Hz throttle instead of waiting for the next tick.
        _lastEngineerRefreshUtc = DateTimeOffset.MinValue;
        UpdateEngineerVisibility();

        // Panel sizes changed: static map scene and pace chart must redraw.
        _forceStaticRebuild = true;
        _lastRenderedSnapshotKey = null;
        _paceSignature = null;
        if (refresh && !_isClosing)
            RefreshDashboard();
    }

    private void SetColumns(
        double tower, double towerMin, double spacer1,
        double map, double mapMin, double spacer2,
        double player, double playerMin)
    {
        TowerColumn.Width = new GridLength(tower, GridUnitType.Star);
        TowerColumn.MinWidth = towerMin;
        SpacerColumn1.Width = new GridLength(spacer1);
        MapColumn.Width = new GridLength(map, GridUnitType.Star);
        MapColumn.MinWidth = mapMin;
        SpacerColumn2.Width = new GridLength(spacer2);
        PlayerColumn.Width = new GridLength(player, GridUnitType.Star);
        PlayerColumn.MinWidth = playerMin;
    }

    // Barra lateral de la maqueta: en ventana estrecha se colapsa a
    // iconos para que torre/mapa/TU COCHE no se recorten.
    private void OnRootSizeChanged(object sender, SizeChangedEventArgs e)
    {
        var compact = e.NewSize.Width < 1280;
        SidebarColumn.Width = new GridLength(compact ? 68 : 204);
        SidebarLogo.Width = SidebarLogo.Height = compact ? 48 : 118;
        SidebarTitle.Visibility = compact ? Visibility.Collapsed : Visibility.Visible;
        SidebarVersionLabel.Visibility = compact ? Visibility.Collapsed : Visibility.Visible;
        foreach (var label in new[]
                 {
                     NavTextTiming, NavTextMap, NavTextTelemetry, NavTextStrategy,
                     NavTextHistory, NavTextSetup, NavTextSpotter, NavTextSession, NavTextSettings
                 })
            label.Visibility = compact ? Visibility.Collapsed : Visibility.Visible;
    }

    private void OnDiagnosticsToggled(object sender, RoutedEventArgs e)
    {
        var show = DiagnosticsPanel.Visibility != Visibility.Visible;
        DiagnosticsPanel.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
        DiagToggleButton.Content = show ? "Diagnóstico ▴" : "Diagnóstico ▾";
    }

    // --- "Tu coche" panel. Every value comes from the snapshot contract;
    // missing data is "—", never invented. ---
    private void UpdatePlayerPanel(SessionSnapshot? snapshot)
    {
        var player = snapshot?.Cars.FirstOrDefault(car => car.IsPlayer);
        if (snapshot is null || player is null)
        {
            PlayerStateLabel.Text = snapshot is null ? "ESPERANDO" : "SIN JUGADOR";
            PlayerStateLabel.Foreground = WaitingBrush;
            PlayerPositionLabel.Text = "P—";
            PlayerNumberLabel.Text = "—";
            PlayerNameLabel.Text = "—";
            PlayerTeamLabel.Text = "—";
            PlayerEmptyLabel.Text = snapshot is null
                ? "Esperando telemetría…"
                : "La fuente no identifica tu coche en este snapshot.";
            PlayerEmptyLabel.Visibility = Visibility.Visible;
            GapAheadLabel.Text = "—";
            GapBehindLabel.Text = "—";
            PlayerLastLapLabel.Text = "—";
            PlayerBestLapLabel.Text = "—";
            PlayerLapsLabel.Text = "—";
            PlayerSectorLabel.Text = "—";
            SectorTimesLabel.Text = "S1 — · S2 — · S3 —";
            SpeedBar.Value = 0;
            ThrottleBar.Value = 0;
            BrakeBar.Value = 0;
            SpeedValueLabel.Text = "— km/h";
            ThrottleValueLabel.Text = "— %";
            BrakeValueLabel.Text = "— %";
            GearLabel.Text = "—";
            SetDrs(null);
            TyreCompoundLabel.Text = "—";
            TyreAgeLabel.Text = "—";
            TyrePressuresLabel.Text = "Presiones: —";
            _lastPaceHistory = Array.Empty<TimeSpan>();
            DrawPace(_lastPaceHistory);
            return;
        }

        PlayerStateLabel.Text = _retentionState == SessionRetentionState.Retained ? "RETENIDO" : "EN PISTA";
        PlayerStateLabel.Foreground = _retentionState == SessionRetentionState.Retained ? WaitingBrush : ConnectedBrush;
        PlayerEmptyLabel.Visibility = Visibility.Collapsed;
        PlayerPositionLabel.Text = player.OverallPosition is int position ? $"P{position}" : "P—";
        PlayerNumberLabel.Text = player.RaceNumber?.ToString(CultureInfo.InvariantCulture) ?? "—";
        PlayerNameLabel.Text = player.Driver.DisplayName;
        PlayerTeamLabel.Text = player.Driver.TeamName ?? player.Driver.CarModel ?? "—";

        var ahead = player.OverallPosition is int playerPos
            ? snapshot.Cars
                .Where(car => car.OverallPosition is int pos && pos < playerPos)
                .OrderByDescending(car => car.OverallPosition)
                .FirstOrDefault()
            : null;
        var behind = player.OverallPosition is int playerPos2
            ? snapshot.Cars
                .Where(car => car.OverallPosition is int pos && pos > playerPos2)
                .OrderBy(car => car.OverallPosition)
                .FirstOrDefault()
            : null;
        GapAheadLabel.Text = ahead is null
            ? "—"
            : $"P{ahead.OverallPosition} {ahead.Driver.DisplayName}  {FormatGapValue(player.IntervalGap)}";
        GapBehindLabel.Text = behind is null
            ? "—"
            : $"P{behind.OverallPosition} {behind.Driver.DisplayName}  {FormatGapValue(behind.IntervalGap)}";

        PlayerLastLapLabel.Text = FormatLapTime(player.LastLap);
        var sessionBest = snapshot.Cars
            .Where(car => car.BestLap is not null)
            .Select(car => car.BestLap!.Value)
            .DefaultIfEmpty()
            .Min();
        var isSessionBest = player.BestLap is TimeSpan best && best == sessionBest;
        PlayerBestLapLabel.Text = player.BestLap is null
            ? "—"
            : FormatLapTime(player.BestLap) + (isSessionBest ? " · PB" : string.Empty);
        PlayerLapsLabel.Text = player.CompletedLaps is int completed
            ? snapshot.TotalLaps is int total && total > 0
                ? $"{completed}/{total}"
                : completed.ToString(CultureInfo.InvariantCulture)
            : "—";
        PlayerSectorLabel.Text = player.CurrentSector is int sector and >= 1 and <= 3
            ? $"S{sector}"
            : "—";
        SectorTimesLabel.Text =
            $"S1 {FormatLapTime(player.Sector1Time)} · S2 {FormatLapTime(player.Sector2Time)} · S3 {FormatLapTime(player.Sector3Time)}";

        SpeedBar.Value = player.SpeedKmh is int speed ? Math.Clamp(speed, 0, 350) : 0;
        SpeedValueLabel.Text = player.SpeedKmh is int kmh ? $"{kmh} km/h" : "— km/h";
        ThrottleBar.Value = player.Throttle is double throttle && double.IsFinite(throttle)
            ? Math.Clamp(throttle, 0, 1) * 100
            : 0;
        ThrottleValueLabel.Text = player.Throttle is double throttleValue && double.IsFinite(throttleValue)
            ? $"{Math.Clamp(throttleValue, 0, 1) * 100:0} %"
            : "— %";
        BrakeBar.Value = player.Brake is double brake && double.IsFinite(brake)
            ? Math.Clamp(brake, 0, 1) * 100
            : 0;
        BrakeValueLabel.Text = player.Brake is double brakeValue && double.IsFinite(brakeValue)
            ? $"{Math.Clamp(brakeValue, 0, 1) * 100:0} %"
            : "— %";
        GearLabel.Text = player.Gear switch
        {
            null => "—",
            <= -1 => "R",
            0 => "N",
            int gear => gear.ToString(CultureInfo.InvariantCulture)
        };
        SetDrs(player.DrsActive);

        TyreCompoundLabel.Text = string.IsNullOrWhiteSpace(player.TyreCompound) ? "—" : player.TyreCompound;
        TyreAgeLabel.Text = player.TyreAgeLaps is int age
            ? age == 1 ? "1 vuelta" : $"{age} vueltas"
            : "—";
        TyrePressuresLabel.Text = player.TyrePressuresBar is { Count: > 0 } pressures
            ? "Presiones: " + string.Join(" · ",
                pressures.Select(value => value.ToString("0.00", CultureInfo.GetCultureInfo("es-ES")))) + " bar"
            : "Presiones: —";

        _lastPaceHistory = snapshot.PlayerLapHistory is { } history
            ? history
            : Array.Empty<TimeSpan>();
        DrawPace(_lastPaceHistory);
    }

    private void SetDrs(bool? active)
    {
        DrsLabel.Text = active switch
        {
            true => "ABIERTO",
            false => "CERRADO",
            null => "—"
        };
        DrsLabel.Foreground = active == true ? ConnectedBrush : GreyBrush;
        DrsBadge.BorderBrush = active == true ? ConnectedBrush : GreyBrush;
    }

    /// <summary>Pace chart: last 5 player laps, faster = higher. Redrawn only on change.</summary>
    private void DrawPace(IReadOnlyList<TimeSpan> history)
    {
        var laps = history.TakeLast(5).ToArray();
        var width = PaceCanvas.ActualWidth;
        var height = PaceCanvas.ActualHeight;
        var signature = $"{width:0}x{height:0}|{string.Join(",", laps.Select(lap => lap.Ticks))}";
        if (signature == _paceSignature)
            return;
        _paceSignature = signature;
        PaceCanvas.Children.Clear();

        if (laps.Length < 2 || width < 40 || height < 30)
        {
            PaceMessageLabel.Visibility = Visibility.Visible;
            PaceRangeLabel.Text = string.Empty;
            return;
        }

        PaceMessageLabel.Visibility = Visibility.Collapsed;
        var min = laps.Min().TotalSeconds;
        var max = laps.Max().TotalSeconds;
        PaceRangeLabel.Text = $"{FormatLapTime(laps.Min())} – {FormatLapTime(laps.Max())}";
        if (max - min < 0.2)
        {
            min -= 0.1;
            max += 0.1;
        }

        const double padX = 8;
        const double padY = 8;
        var points = new PointCollection();
        for (var index = 0; index < laps.Length; index++)
        {
            var x = padX + index * (width - 2 * padX) / (laps.Length - 1);
            var fraction = (laps[index].TotalSeconds - min) / (max - min);
            var y = padY + fraction * (height - 2 * padY);
            points.Add(new Point(x, y));
        }

        PaceCanvas.Children.Add(new Polyline
        {
            Stroke = CyanBrush,
            StrokeThickness = 2,
            StrokeLineJoin = PenLineJoin.Round,
            Points = points,
            IsHitTestVisible = false
        });
        foreach (var point in points)
        {
            var dot = new Ellipse
            {
                Width = 6,
                Height = 6,
                Fill = CyanBrush,
                IsHitTestVisible = false
            };
            Canvas.SetLeft(dot, point.X - 3);
            Canvas.SetTop(dot, point.Y - 3);
            PaceCanvas.Children.Add(dot);
        }
    }

    private static string FormatLapTime(TimeSpan? time) =>
        time is null ? "—" : $"{(int)time.Value.TotalMinutes}:{time.Value.Seconds:00}.{time.Value.Milliseconds:000}";

    private static string FormatLeaderGap(CarTelemetry car)
    {
        if (car.OverallPosition == 1)
            return "—";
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

        // Invariant culture: gaps always with a decimal point (+1.139),
        // consistent with lap times, whatever the Windows locale is.
        return gap.Unit switch
        {
            GapUnit.Seconds => "+" + gap.Value.ToString("0.000", CultureInfo.InvariantCulture),
            GapUnit.Laps => "+" + gap.Value.ToString("0.##", CultureInfo.InvariantCulture) + "v",
            GapUnit.Meters => "+" + gap.Value.ToString("0", CultureInfo.InvariantCulture) + "m",
            GapUnit.Kilometers => "+" + gap.Value.ToString("0.000", CultureInfo.InvariantCulture) + "km",
            GapUnit.TrackProgress => "+" + gap.Value.ToString("P1", CultureInfo.InvariantCulture),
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
        if (_demoSnapshot is not null)
        {
            FillDemoAdapterRows();
            return;
        }

        // Counters change on almost every poll, so refreshing this panel at render rate
        // only recreates its items 60 times a second. Once a second is plenty here.
        // Rows are pooled and updated in place, like the timing tower.
        var now = DateTimeOffset.UtcNow;
        if (now - _lastAdapterRefreshUtc < TimeSpan.FromSeconds(1))
            return;

        _lastAdapterRefreshUtc = now;
        var diagnostics = _diagnosticsCollector.GetSnapshot()
            .OrderBy(item => AdapterOrder(item.SimulatorId))
            .ToArray();

        while (_adapterRows.Count < diagnostics.Length)
            _adapterRows.Add(new AdapterStatusRowViewModel());
        while (_adapterRows.Count > diagnostics.Length)
            _adapterRows.RemoveAt(_adapterRows.Count - 1);

        for (var index = 0; index < diagnostics.Length; index++)
        {
            var item = diagnostics[index];
            var row = _adapterRows[index];
            var lastData = LatestOf(item.LastPacketAt, item.LastSampleAt, item.LastSnapshotAt);
            var live = item.State == AdapterConnectionState.Connected &&
                       lastData is not null &&
                       now - lastData.Value < TimeSpan.FromSeconds(5);

            row.DisplayName = item.DisplayName;
            row.ShortName = SimulatorDisplayName(item.SimulatorId);
            row.State = live ? "En vivo" : FormatAdapterState(item.State);
            row.StateShort = item.State switch
            {
                AdapterConnectionState.Faulted => "error",
                _ when live => "en vivo",
                AdapterConnectionState.Connected or AdapterConnectionState.Connecting => "esperando",
                _ => "esperando"
            };
            row.DotBrush = item.State switch
            {
                AdapterConnectionState.Faulted => ErrorBrush,
                _ when live => ConnectedBrush,
                _ => GreyBrush
            };
            row.Traffic = FormatTraffic(item);
            row.LastSample = FormatAge(lastData);
            row.Detail = item.StatusDetail ?? item.LastError ?? string.Empty;
        }
    }

    private static int AdapterOrder(string simulatorId) => simulatorId.ToLowerInvariant() switch
    {
        "lmu" => 0,
        "acc" => 1,
        "f1" => 2,
        "assetto_corsa_2014" => 3,
        "assetto_corsa_evo" => 4,
        "rf2" => 5,
        "ams2" => 6,
        _ => 7
    };

    private static DateTimeOffset? LatestOf(params DateTimeOffset?[] values)
    {
        DateTimeOffset? latest = null;
        foreach (var value in values)
        {
            if (value is not null && (latest is null || value > latest))
                latest = value;
        }

        return latest;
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
            hints.Add("AC1: memoria nativa; rivales con app Lua CSP o puente JSON opcional");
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
        // Fast path: same circuit, usable definition already drawn, same
        // canvas/layers and revalidated within the last second -> only
        // marker positions change. Skips catalog/overlay lookups, bounds
        // over thousands of centerline points and label building that
        // used to run on every snapshot at poll rate.
        if (_fastMapDefinition is not null &&
            _fastMapIdentityKey == new TrackIdentity(
                snapshot.SimulatorId, snapshot.TrackId, snapshot.TrackLayout, snapshot.TrackName).Key &&
            _forceRelearnIdentityKey is null &&
            Math.Abs(MapCanvas.ActualWidth - _fastMapWidth) < 0.5 &&
            Math.Abs(MapCanvas.ActualHeight - _fastMapHeight) < 0.5 &&
            ShowReferenceImage == _fastMapShowImage &&
            ShowOutline == _fastMapShowOutline &&
            DateTimeOffset.UtcNow < _fastMapValidUntilUtc &&
            TryRenderMarkersFast(snapshot, _fastMapDefinition, _fastMapViewport))
            return;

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
        // Synthetic XY must never be learned or saved as a real outline.
        if (!snapshot.IsSynthetic && identity.IsKnown && worldPoints.Length > 0 && (!usable || relearnActive))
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
        if (_demoSnapshot is not null)
            return false; // screenshot demo data is never persisted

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

            // Paused/menu telemetry can report every car at the world
            // origin, far outside the circuit: drawing that exact XY
            // stacks all markers in a canvas corner (Ivan, Catalunya
            // retained). Fall back to lap-progress projection for those
            // cars, counted and labelled approximate below.
            if (success && exact &&
                !TrackMapProjection.IsPlausibleOnTrack(track.Centerline, coordinate))
            {
                var progress = car.LapProgress ??
                    (position?.Kind == PositionKind.TrackProgress ? position.Progress : null);
                if (progress is double lapProgress &&
                    TrackMapProjection.TryProjectProgress(track, lapProgress, out var projectedCoordinate))
                {
                    coordinate = projectedCoordinate;
                    exact = false;
                }
                else
                {
                    success = false;
                }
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
        var (minX, maxX, minY, maxY) = BoundsOf(track.Centerline);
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
        // Arm the fast path only for exact-XY rendering without relearn:
        // projected/learning states keep the full path and its labels.
        if (modeOverride is null && projectedCount == 0 && exactCount > 0)
        {
            _fastMapIdentityKey = identity.Key;
            _fastMapDefinition = track;
            _fastMapViewport = effective;
            _fastMapWidth = width;
            _fastMapHeight = height;
            _fastMapShowImage = ShowReferenceImage;
            _fastMapShowOutline = ShowOutline;
            _fastMapValidUntilUtc = DateTimeOffset.UtcNow.AddSeconds(1);
        }
        else
        {
            _fastMapIdentityKey = null;
            _fastMapDefinition = null;
        }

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
        IReadOnlyList<TrackCoordinate> points)
    {
        var minX = double.MaxValue; var maxX = double.MinValue;
        var minY = double.MaxValue; var maxY = double.MinValue;
        foreach (var point in points)
        {
            if (point.X < minX) minX = point.X;
            if (point.X > maxX) maxX = point.X;
            if (point.Y < minY) minY = point.Y;
            if (point.Y > maxY) maxY = point.Y;
        }
        return (minX, maxX, minY, maxY);
    }

    /// <summary>Marker-only render for the fast path: exact XY cars into
    /// the reused buffer, no LINQ, no labels, no scene work. Returns
    /// false (full RenderMap) if any car cannot be placed exactly.</summary>
    private bool TryRenderMarkersFast(
        SessionSnapshot snapshot, TrackDefinition track, MapViewportTransform viewport)
    {
        TrackMapTransform? transform = null;
        if (track.Calibration is not null &&
            !TrackMapTransform.TryCreate(track.Calibration, out transform))
            return false;
        _markerBuffer.Clear();
        for (var index = 0; index < snapshot.Cars.Count; index++)
        {
            var car = snapshot.Cars[index];
            TrackCoordinate coordinate;
            if (transform is not null && car.WorldPosition is { Kind: PositionKind.World3D } world &&
                world.X is double wx && world.Y is double wy && world.Z is double wz)
            {
                if (!transform.TryProject(wx, wy, wz, out coordinate))
                    continue;
            }
            else if (transform is not null && car.WorldPosition is { Kind: PositionKind.TrackLocal2D } local &&
                     local.X is double lx && local.Y is double ly)
            {
                if (!transform.TryProject(lx, 0, ly, out coordinate))
                    continue;
            }
            else if (GetWorldPoint(car) is { } point && track.Calibration is null)
            {
                coordinate = new TrackCoordinate(point.X, point.Y);
            }
            else
            {
                return false;
            }
            if (!TrackMapProjection.IsPlausibleOnTrack(track.Centerline, coordinate))
                return false; // full render: progress fallback, labelled
            var mapped = viewport.ToViewport(coordinate);
            _markerBuffer.Add(new CanvasMarker(car, index, mapped.X, mapped.Y));
        }
        if (_markerBuffer.Count == 0)
            return false;
        UpdateMarkers(_markerBuffer);
        return true;
    }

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

    private void AddOutline(MapViewportTransform viewport, IReadOnlyList<TrackCoordinate> points, bool closed) =>
        TrackMapStyle.AddOutline(MapCanvas, viewport, points, closed);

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
        _targetMarkers = markers;
        UpdateMarkerClassInfo(markers);
        _pointBuffer.Clear();
        foreach (var marker in markers)
            _pointBuffer.Add(new MapMarkerInterpolator.Point(
                marker.Car.ParticipantId ?? marker.Car.Driver.DriverId, marker.X, marker.Y));
        // Retained/paused data must stay frozen exactly as recorded.
        // Ingest only: the caller advanced interpolation for this frame
        // BEFORE ingesting, so the segment starts from what is on screen
        // and the next frames glide toward this newest exact point.
        _markerInterpolator.Ingest(_pointBuffer, RenderClock.Elapsed.TotalSeconds,
            snap: _retentionState == SessionRetentionState.Retained || _demoSnapshot is not null);
        ApplyMarkers(_targetMarkers,
            _markerInterpolator.Sample(RenderClock.Elapsed.TotalSeconds));
    }

    /// <summary>
    /// Map markers coloured by vehicle class with the class position as
    /// label ("Hyper P2"), same per-session colour assignment as the
    /// tower chips, so a class never changes colour between tower and
    /// map and two classes never share one. Monoclass/no-class sessions
    /// keep the team/player colours and no class label.
    /// </summary>
    private void UpdateMarkerClassInfo(IReadOnlyList<CanvasMarker> markers)
    {
        _markerClassInfo.Clear();
        if (markers.Count == 0)
            return;
        var categorised = MulticlassTower.Categorise(
            markers.Select(marker => marker.Car).ToArray());
        if (!categorised.IsMulticlass)
            return;
        var classColors = MulticlassTower.AssignClassColors(categorised.Classes);
        foreach (var entry in categorised.Entries)
        {
            if (entry.ClassName is null)
                continue;
            var id = entry.Car.ParticipantId ?? entry.Car.Driver.DriverId;
            var label = MulticlassTower.ShortLabel(entry.ClassName) +
                (entry.ClassPosition is int classPos ? $" P{classPos}" : string.Empty);
            _markerClassInfo[id] = (ClassChipBrush(entry.ClassName, classColors), label);
        }
    }

    /// <summary>Called on every display frame before ingesting new data:
    /// markers glide at display rate between telemetry snapshots
    /// (TIMING and MAPA share this one map).</summary>
    private void AdvanceMarkerInterpolation()
    {
        if (_targetMarkers.Count == 0)
            return;
        ApplyMarkers(_targetMarkers,
            _markerInterpolator.Sample(RenderClock.Elapsed.TotalSeconds));
    }

    private void ApplyMarkers(
        IReadOnlyList<CanvasMarker> markers,
        IReadOnlyDictionary<string, (double X, double Y)> shown)
    {
        while (_markerPool.Count < markers.Count)
        {
            var visual = new MarkerVisual();
            MarkerCanvas.Children.Add(visual.Ellipse);
            MarkerCanvas.Children.Add(visual.Label);
            MarkerCanvas.Children.Add(visual.NameLabel);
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
                    visual.NameLabel.Visibility = Visibility.Collapsed;
                }
                continue;
            }

            var marker = markers[index];
            var id = marker.Car.ParticipantId ?? marker.Car.Driver.DriverId;
            var x = shown.TryGetValue(id, out var point) ? point.X : marker.X;
            var y = shown.TryGetValue(id, out point) ? point.Y : marker.Y;
            if (visual.Ellipse.Visibility != Visibility.Visible)
            {
                visual.Ellipse.Visibility = Visibility.Visible;
                visual.Label.Visibility = Visibility.Visible;
            }

            var isLeader = marker.Car.OverallPosition == 1;
            var size = marker.Car.IsPlayer ? 24d : isLeader ? 20d : 18d;
            if (visual.Size != size)
            {
                visual.Size = size;
                visual.Ellipse.Width = size;
                visual.Ellipse.Height = size;
                visual.Label.Width = size;
                visual.LastX = double.NaN; // force reposition at new size
            }

            var classInfo = _markerClassInfo.TryGetValue(id, out var info)
                ? info
                : ((Brush Fill, string Label)?)null;
            var fill = classInfo?.Fill ?? GetCarBrush(marker.Car);
            if (!ReferenceEquals(visual.Fill, fill))
            {
                visual.Fill = fill;
                visual.Ellipse.Fill = fill;
            }

            var stroke = marker.Car.IsPlayer ? CyanBrush : isLeader ? GoldBrush : MarkerStrokeBrush;
            if (!ReferenceEquals(visual.Stroke, stroke))
            {
                visual.Stroke = stroke;
                visual.Ellipse.Stroke = stroke;
                visual.Ellipse.StrokeThickness = marker.Car.IsPlayer || isLeader ? 2.5 : 1.5;
            }

            // Strings only when the underlying fields change: building
            // tooltip/label text for 37 cars every frame was pure churn.
            if (visual.DriverName != marker.Car.Driver.DisplayName ||
                visual.CarModel != marker.Car.Driver.CarModel)
            {
                visual.DriverName = marker.Car.Driver.DisplayName;
                visual.CarModel = marker.Car.Driver.CarModel;
                visual.Ellipse.ToolTip =
                    $"{visual.DriverName} · {visual.CarModel ?? "Coche no identificado"}" +
                    (classInfo is { } tip ? $" · {tip.Label}" : string.Empty);
            }
            var labelValue = marker.Car.OverallPosition ?? marker.Car.RaceNumber ?? marker.Index + 1;
            if (visual.LabelValue != labelValue)
            {
                visual.LabelValue = labelValue;
                visual.Label.Text = labelValue.ToString(CultureInfo.InvariantCulture);
            }
            // Multiclass: every marker carries its class + class
            // position; the player keeps his name in front of it.
            var nameText = classInfo is { } ci
                ? marker.Car.IsPlayer
                    ? $"{marker.Car.Driver.DisplayName} · {ci.Label}"
                    : ci.Label
                : marker.Car.IsPlayer ? marker.Car.Driver.DisplayName : null;
            if (visual.NameText != nameText)
            {
                visual.NameText = nameText;
                visual.NameLabel.Text = nameText ?? string.Empty;
                visual.NameLabel.Foreground =
                    marker.Car.IsPlayer ? CyanBrush : MarkerLabelBrush;
                visual.NameLabel.Visibility = nameText is null ? Visibility.Collapsed : Visibility.Visible;
            }

            // RenderTransform, not Canvas.Left/Top: moving markers must
            // not invalidate layout of the whole canvas every frame.
            if (Math.Abs(x - visual.LastX) > 0.05 || Math.Abs(y - visual.LastY) > 0.05)
            {
                visual.LastX = x;
                visual.LastY = y;
                visual.EllipseTransform.X = x - size / 2;
                visual.EllipseTransform.Y = y - size / 2;
                visual.LabelTransform.X = x - size / 2;
                visual.LabelTransform.Y = y - 7;
                // Keep the name/class label inside the canvas: flip to
                // the left near the right edge and clamp vertically, so
                // the player label is never clipped in a corner.
                var labelWidth = Math.Max(40, (visual.NameText?.Length ?? 0) * 7 + 8);
                var canvasWidth = MarkerCanvas.ActualWidth;
                var canvasHeight = MarkerCanvas.ActualHeight;
                var nameX = x + size / 2 + 4;
                if (canvasWidth > 0 && nameX + labelWidth > canvasWidth)
                    nameX = Math.Max(0, x - size / 2 - 4 - labelWidth);
                visual.NameTransform.X = nameX;
                visual.NameTransform.Y = canvasHeight > 0
                    ? Math.Clamp(y - 8, 0, Math.Max(0, canvasHeight - 16))
                    : y - 8;
            }
        }
    }

    private Brush? TryGetTeamBrush(CarTelemetry car)
    {
        if (string.IsNullOrWhiteSpace(car.TeamColor))
            return null;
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

        return null;
    }

    /// <summary>
    /// Chip colour from the per-session assignment: canonical colour
    /// per known class, distinct fallback per unknown class, so two
    /// classes on screen never share a colour (the old name hash put
    /// Hyper and GTE on the same green in LMU).
    /// </summary>
    private static readonly Dictionary<int, Brush> ClassBrushCache = new();

    private static Brush ClassChipBrush(
        string? className,
        IReadOnlyDictionary<string, MulticlassTower.ClassColor> classColors)
    {
        if (className is not null &&
            classColors.TryGetValue(className, out var color))
        {
            var key = (color.R << 16) | (color.G << 8) | color.B;
            if (!ClassBrushCache.TryGetValue(key, out var brush))
                ClassBrushCache[key] = brush = FrozenBrush(color.R, color.G, color.B);
            return brush;
        }
        return GreyBrush;
    }

    /// <summary>Team colour bar in the tower; grey when the source gives none.</summary>
    private Brush GetTeamBarBrush(CarTelemetry car) => TryGetTeamBrush(car) ?? GreyBrush;

    private Brush GetCarBrush(CarTelemetry car) =>
        TryGetTeamBrush(car) ?? (car.IsPlayer ? CyanBrush : RivalBrush);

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
        // AJUSTES mirrors the same toggles; disable them when no calibrated
        // image exists for this circuit instead of pretending they do something.
        if (ReferenceImageCheckBoxSettings.IsEnabled != visible)
            ReferenceImageCheckBoxSettings.IsEnabled = visible;
        if (OutlineCheckBoxSettings.IsEnabled != visible)
            OutlineCheckBoxSettings.IsEnabled = visible;
    }

    private void UpdateRelearnButtonState()
    {
        var enabled = _currentIdentity is { IsKnown: true } && _currentHasWorldPoints;
        if (RelearnButton.IsEnabled != enabled)
            RelearnButton.IsEnabled = enabled;
        if (RelearnButtonSettings.IsEnabled != enabled)
            RelearnButtonSettings.IsEnabled = enabled;
    }

    private void OnMapLayerToggled(object sender, RoutedEventArgs e)
    {
        _forceStaticRebuild = true;
        _fastMapIdentityKey = null;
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
                Width = 18,
                Height = 18,
                Fill = RivalBrush,
                Stroke = MarkerStrokeBrush,
                StrokeThickness = 1.5
            };
            Label = new TextBlock
            {
                Width = 18,
                Foreground = MarkerLabelBrush,
                FontFamily = new FontFamily("Cascadia Mono, Consolas"),
                FontSize = 10,
                FontWeight = FontWeights.Bold,
                TextAlignment = TextAlignment.Center,
                IsHitTestVisible = false
            };
            NameLabel = new TextBlock
            {
                Foreground = CyanBrush,
                FontSize = 11,
                FontWeight = FontWeights.Bold,
                IsHitTestVisible = false,
                Visibility = Visibility.Collapsed
            };
            Ellipse.RenderTransform = EllipseTransform;
            Label.RenderTransform = LabelTransform;
            NameLabel.RenderTransform = NameTransform;
            Panel.SetZIndex(Ellipse, 1);
            Panel.SetZIndex(Label, 2);
            Panel.SetZIndex(NameLabel, 2);
        }

        public Ellipse Ellipse { get; }
        public TextBlock Label { get; }
        public TextBlock NameLabel { get; }
        public TranslateTransform EllipseTransform { get; } = new();
        public TranslateTransform LabelTransform { get; } = new();
        public TranslateTransform NameTransform { get; } = new();
        public string? DriverName { get; set; }
        public string? CarModel { get; set; }
        public int LabelValue { get; set; } = int.MinValue;
        public string? NameText { get; set; }
        public double LastX { get; set; } = double.NaN;
        public double LastY { get; set; } = double.NaN;
        public Brush? Fill { get; set; }
        public Brush? Stroke { get; set; }
        public string? ToolTipText { get; set; }
        public double Size { get; set; } = 18;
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
