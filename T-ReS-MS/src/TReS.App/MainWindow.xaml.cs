using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Collections.ObjectModel;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;
using System.Windows.Threading;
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

    private readonly TelemetryAppSettings _settings;
    private readonly ObservableCollection<CarRowViewModel> _carRows = new();
    private readonly TelemetryCoordinator _coordinator;
    private readonly IReadOnlyList<ITelemetryAdapter> _adapters;
    private readonly TelemetryDiagnosticsCollector _diagnosticsCollector;
    private TrackDefinitionCatalog _trackCatalog;
    private readonly TrackOutlineRecorder _outlineRecorder = new();
    private readonly string _trackDirectory;
    private readonly DispatcherTimer _renderTimer;
    private readonly Dictionary<string, Brush> _teamBrushes = new(StringComparer.OrdinalIgnoreCase);
    private bool _isClosing;
    private string _lastAdapterSignature = string.Empty;
    private DateTimeOffset _lastAdapterRefreshUtc = DateTimeOffset.MinValue;
    private string _lastMapSignature = string.Empty;

    public MainWindow()
    {
        InitializeComponent();
        _settings = TelemetryAppSettings.Load(out var settingsError);
        _adapters = CreateAdapters(_settings);
        _coordinator = new TelemetryCoordinator(
            _adapters,
            TimeSpan.FromMilliseconds(33),
            TimeSpan.FromSeconds(2));
        _diagnosticsCollector = new TelemetryDiagnosticsCollector(_coordinator, _adapters);
        _trackDirectory = System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "T-ReS-MS", "tracks");
        _trackCatalog = TrackDefinitionCatalog.Load(_trackDirectory);
        ClassificationGrid.ItemsSource = _carRows;

        _renderTimer = new DispatcherTimer(DispatcherPriority.Render)
        {
            Interval = TimeSpan.FromMilliseconds(33)
        };
        _renderTimer.Tick += (_, _) => RefreshDashboard();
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
        _renderTimer.Start();
    }

    private async void OnClosing(object? sender, CancelEventArgs e)
    {
        if (_isClosing)
            return;

        e.Cancel = true;
        _isClosing = true;
        _renderTimer.Stop();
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

    private void RefreshDashboard()
    {
        var snapshots = _coordinator.GetLatestSnapshots();
        var active = SelectSnapshot(snapshots, _settings.PreferredSimulator);
        RefreshAdapterStatuses();

        if (active is null)
        {
            ConnectionLabel.Text = "ESPERANDO TELEMETRÍA";
            ConnectionLabel.Foreground = WaitingBrush;
            TrackLabel.Text = "Esperando datos del circuito";
            SessionPhaseLabel.Text = "Sin snapshot válido";
            CarCountLabel.Text = "—";
            ProvisionalLabel.Text = string.Empty;
            UpdateCarRows(Array.Empty<CarTelemetry>());
            RenderEmptyMap("La aplicación está escuchando. Esperando datos válidos del simulador.");
            return;
        }

        ConnectionLabel.Text = $"{active.SimulatorId.ToUpperInvariant()} · DATOS RECIBIDOS";
        ConnectionLabel.Foreground = ConnectedBrush;
        TrackLabel.Text = _trackCatalog.TryGet(active.SimulatorId, active.TrackId, active.TrackName, active.TrackLayout, out var trackDefinition) && trackDefinition is not null
            ? string.IsNullOrWhiteSpace(trackDefinition.Layout) ? trackDefinition.DisplayName : $"{trackDefinition.DisplayName} · {trackDefinition.Layout}"
            : BuildTrackLabel(active);
        SessionPhaseLabel.Text = active.Phase.ToString();
        CarCountLabel.Text = active.Cars.Count.ToString(CultureInfo.InvariantCulture);
        ProvisionalLabel.Text = active.IsProvisional ? "CLASIFICACIÓN PROVISIONAL" : string.Empty;

        UpdateCarRows(active.Cars);
        RenderMapIfChanged(active);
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
        // only recreates its items 30 times a second. Once a second is plenty here.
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

    private void RenderMapIfChanged(SessionSnapshot snapshot)
    {
        // The store rejects snapshots that are not newer than the last accepted one,
        // so simulator + source timestamp identifies the data. Skip the redraw (which
        // recreates every canvas element) when nothing visible has changed.
        var signature =
            $"{snapshot.SimulatorId}|{snapshot.SourceTimestamp.UtcTicks}|{snapshot.TrackId}|{snapshot.TrackLayout}" +
            $"|{MapCanvas.ActualWidth:0}x{MapCanvas.ActualHeight:0}";
        if (signature == _lastMapSignature)
            return;

        _lastMapSignature = signature;
        RenderMap(snapshot);
    }

    private void RenderMap(SessionSnapshot snapshot)
    {
        MapCanvas.Children.Clear();

        // The circuit identity always comes from the live session telemetry
        // (simulator + track id/name + layout). A catalog definition, whether
        // user-calibrated or previously learned for this exact circuit, wins.
        var identity = new TrackIdentity(
            snapshot.SimulatorId, snapshot.TrackId, snapshot.TrackLayout, snapshot.TrackName);
        var worldPoints = snapshot.Cars
            .Select((car, index) => new { Car = car, Index = index, Point = GetWorldPoint(car) })
            .Where(item => item.Point is not null)
            .Select(item => new MapPoint(item.Car, item.Index, item.Point!.Value.X, item.Point.Value.Y))
            .ToArray();

        // Exact XY always wins over progress projection. A catalog definition
        // is only used when it can place the cars from their real coordinates
        // (learned outline in world coordinates, or a user calibration), or
        // when the source gives no XY at all and projection is the labelled
        // fallback. An uncalibrated catalog geometry must never demote exact
        // positions to approximate ones.
        if (_trackCatalog.TryGet(snapshot.SimulatorId, snapshot.TrackId, snapshot.TrackName, snapshot.TrackLayout, out var track) &&
            track is not null &&
            (worldPoints.Length == 0 || track.IsLearnedOutline || track.Calibration is not null))
        {
            RenderTrackDefinition(snapshot, track);
            return;
        }

        if (worldPoints.Length > 0)
        {
            // No outline for this circuit yet: learn it from the reference
            // car's trajectory (player when identified) while drawing the
            // cars at their real XY positions. Unknown circuit identity is
            // never learned or persisted, so outlines cannot cross circuits.
            TrackOutlineState? outline = null;
            if (identity.IsKnown)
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
                    var saved = TrySaveLearnedOutline(identity, outline.Points);
                    if (saved)
                    {
                        _trackCatalog = TrackDefinitionCatalog.Load(_trackDirectory);
                        if (_trackCatalog.TryGet(snapshot.SimulatorId, snapshot.TrackId,
                                snapshot.TrackName, snapshot.TrackLayout, out var learned) &&
                            learned is not null)
                        {
                            RenderTrackDefinition(snapshot, learned);
                            MapModeLabel.Text = "POSICIONES XY EXACTAS · TRAZADO APRENDIDO";
                            MapMessage.Text = $"{identity.EffectiveDisplayName}: coches en su XY real; contorno aprendido de la trayectoria y guardado.";
                            return;
                        }
                    }
                }
            }

            RenderWorldPoints(worldPoints, outline?.Points, outline?.IsClosed ?? false);
            if (!identity.IsKnown)
            {
                MapModeLabel.Text = "POSICIONES XY EXACTAS · SIN TRAZADO";
                MapMessage.Text = "Posiciones XY reales. El simulador no identifica el circuito: no se aprende ni se aplica ningún trazado.";
            }
            else if (outline is { IsClosed: true })
            {
                MapModeLabel.Text = "POSICIONES XY EXACTAS · TRAZADO APRENDIDO";
                MapMessage.Text = $"{identity.EffectiveDisplayName}: coches en su XY real; contorno = trayectoria real aprendida en esta sesión.";
            }
            else
            {
                MapModeLabel.Text = "POSICIONES XY EXACTAS · APRENDIENDO TRAZADO";
                MapMessage.Text = outline is null
                    ? $"{identity.EffectiveDisplayName}: esperando trayectoria para aprender el trazado."
                    : $"{identity.EffectiveDisplayName}: aprendiendo trazado ({outline.Coverage:P0}). Da una vuelta completa para ver el circuito entero.";
            }

            MapMessage.HorizontalAlignment = HorizontalAlignment.Left;
            MapMessage.VerticalAlignment = VerticalAlignment.Top;
            MapMessage.Margin = new Thickness(10, 8, 0, 0);
            MapMessage.Visibility = Visibility.Visible;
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
            RenderProgressPoints(progressPoints.Select(item => new MapPoint(item.Car, item.Index, item.Progress!.Value, 0)).ToArray());
            MapModeLabel.Text = "PROGRESO DE VUELTA (APROX.) · SIN TRAZADO";
            MapMessage.Text = "Sin coordenadas XY ni trazado para este circuito: esto es solo progreso de vuelta, no el mapa del circuito.";
            MapMessage.HorizontalAlignment = HorizontalAlignment.Left;
            MapMessage.VerticalAlignment = VerticalAlignment.Top;
            MapMessage.Margin = new Thickness(10, 8, 0, 0);
            MapMessage.Visibility = Visibility.Visible;
            return;
        }

        MapModeLabel.Text = "SIN COORDENADAS";
        RenderEmptyMap("La fuente no proporciona coordenadas válidas para dibujar los coches.");
    }

    private bool TrySaveLearnedOutline(TrackIdentity identity, IReadOnlyList<TrackCoordinate> points)
    {
        try
        {
            LearnedTrackOutlineStore.Save(_trackDirectory, identity, points);
            return true;
        }
        catch (Exception ex) when (ex is System.IO.IOException or UnauthorizedAccessException or ArgumentException)
        {
            // Learning continues in memory; persistence failure must not break the dashboard.
            return false;
        }
    }

    private void RenderTrackDefinition(SessionSnapshot snapshot, TrackDefinition track)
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

        RenderTrackGeometry(track.Centerline, projected);
        if (projected.Count == 0)
        {
            MapModeLabel.Text = "GEOMETRÍA CARGADA";
            MapMessage.Text = track.Calibration is null
                ? "Circuito cargado. XYZ/2D requiere una calibración de tres puntos; TrackProgress se proyecta automáticamente."
                : "Circuito calibrado. Esperando posiciones compatibles.";
            MapMessage.HorizontalAlignment = HorizontalAlignment.Center;
            MapMessage.VerticalAlignment = VerticalAlignment.Center;
            MapMessage.Margin = new Thickness(18);
            MapMessage.Visibility = Visibility.Visible;
            return;
        }

        var outlineSource = track.IsLearnedOutline
            ? "contorno aprendido de la trayectoria real"
            : "geometría de catálogo calibrada por el usuario";
        if (projectedCount == 0)
        {
            MapModeLabel.Text = track.IsLearnedOutline
                ? "POSICIONES XY EXACTAS · TRAZADO APRENDIDO"
                : "POSICIONES XY EXACTAS · GEOMETRÍA CALIBRADA";
            MapMessage.Text = $"Coches en su XY real sobre {outlineSource}.";
        }
        else if (exactCount == 0)
        {
            MapModeLabel.Text = "POSICIONES PROYECTADAS (APROX.)";
            MapMessage.Text = $"Sin XY de la fuente: posiciones estimadas por progreso sobre {outlineSource}.";
        }
        else
        {
            MapModeLabel.Text = "XY EXACTAS + PROYECTADAS (APROX.)";
            MapMessage.Text = $"{exactCount} coches en su XY real y {projectedCount} estimados por progreso sobre {outlineSource}.";
        }
        MapMessage.HorizontalAlignment = HorizontalAlignment.Left;
        MapMessage.VerticalAlignment = VerticalAlignment.Top;
        MapMessage.Margin = new Thickness(10, 8, 0, 0);
        MapMessage.Visibility = Visibility.Visible;
    }

    private void RenderTrackGeometry(
        IReadOnlyList<TrackCoordinate> centerline,
        IReadOnlyList<MapPoint> markers)
    {
        var width = MapCanvas.ActualWidth;
        var height = MapCanvas.ActualHeight;
        if (width < 80 || height < 80 || centerline.Count < 2)
            return;

        // Bounds come from the centerline only: a miscalibrated marker far away must
        // not shrink the whole track. The canvas clips markers outside the bounds.
        const double margin = 30;
        var minX = centerline.Min(point => point.X);
        var maxX = centerline.Max(point => point.X);
        var minY = centerline.Min(point => point.Y);
        var maxY = centerline.Max(point => point.Y);
        // Uniform scale on both axes: the circuit keeps its real proportions
        // instead of stretching to fill the panel.
        if (!MapViewportTransform.TryCreate(minX, maxX, minY, maxY, width, height, margin, out var viewport))
            return;

        Point ToCanvas(TrackCoordinate point)
        {
            var mapped = viewport.ToViewport(point);
            return new Point(mapped.X, mapped.Y);
        }

        var linePoints = new PointCollection(centerline.Select(ToCanvas));
        // The centerline is a closed loop; close it unless the data already repeats the start.
        if (!centerline[^1].Equals(centerline[0]))
            linePoints.Add(ToCanvas(centerline[0]));

        var mapLine = new Polyline
        {
            Stroke = MapLineBrush,
            StrokeThickness = 4,
            StrokeLineJoin = PenLineJoin.Round,
            Points = linePoints
        };
        MapCanvas.Children.Add(mapLine);

        foreach (var marker in markers)
        {
            var mapped = viewport.ToViewport(new TrackCoordinate(marker.X, marker.Y));
            AddMapMarker(marker, mapped.X, mapped.Y);
        }
    }

    private void RenderWorldPoints(
        IReadOnlyList<MapPoint> points,
        IReadOnlyList<TrackCoordinate>? outline = null,
        bool outlineClosed = false)
    {
        var width = MapCanvas.ActualWidth;
        var height = MapCanvas.ActualHeight;
        if (width < 80 || height < 80)
            return;

        const double margin = 30;
        var boundsPoints = points.Select(point => new TrackCoordinate(point.X, point.Y))
            .Concat(outline ?? Array.Empty<TrackCoordinate>())
            .ToArray();
        var minX = boundsPoints.Min(point => point.X);
        var maxX = boundsPoints.Max(point => point.X);
        var minY = boundsPoints.Min(point => point.Y);
        var maxY = boundsPoints.Max(point => point.Y);
        if (!MapViewportTransform.TryCreate(minX, maxX, minY, maxY, width, height, margin, out var viewport))
            return;

        Point ToCanvas(double x, double y)
        {
            var mapped = viewport.ToViewport(new TrackCoordinate(x, y));
            return new Point(mapped.X, mapped.Y);
        }

        if (outline is { Count: >= 2 })
        {
            var linePoints = new PointCollection(outline.Select(point => ToCanvas(point.X, point.Y)));
            if (outlineClosed && !outline[^1].Equals(outline[0]))
                linePoints.Add(ToCanvas(outline[0].X, outline[0].Y));
            MapCanvas.Children.Add(new Polyline
            {
                Stroke = MapLineBrush,
                StrokeThickness = 4,
                StrokeLineJoin = PenLineJoin.Round,
                Points = linePoints
            });
        }

        foreach (var point in points)
        {
            var canvasPoint = ToCanvas(point.X, point.Y);
            AddMapMarker(point, canvasPoint.X, canvasPoint.Y);
        }
    }

    private void RenderProgressPoints(IReadOnlyList<MapPoint> points)
    {
        var width = MapCanvas.ActualWidth;
        var height = MapCanvas.ActualHeight;
        if (width < 80 || height < 80)
            return;

        const double margin = 24;
        var y = height / 2;
        MapCanvas.Children.Add(new Line
        {
            X1 = margin,
            X2 = width - margin,
            Y1 = y,
            Y2 = y,
            Stroke = MapLineBrush,
            StrokeThickness = 3
        });

        foreach (var point in points)
        {
            var progress = Math.Clamp(point.X, 0, 1);
            var x = margin + progress * (width - 2 * margin);
            AddMapMarker(point, x, y);
        }
    }

    private void AddMapMarker(MapPoint point, double x, double y)
    {
        var marker = new Ellipse
        {
            Width = point.Car.IsPlayer ? 14 : 10,
            Height = point.Car.IsPlayer ? 14 : 10,
            Fill = GetCarBrush(point.Car),
            Stroke = MarkerStrokeBrush,
            StrokeThickness = 1.5,
            ToolTip = $"{point.Car.Driver.DisplayName} · {point.Car.Driver.CarModel ?? "Coche no identificado"}"
        };
        Canvas.SetLeft(marker, x - marker.Width / 2);
        Canvas.SetTop(marker, y - marker.Height / 2);
        MapCanvas.Children.Add(marker);

        var label = new TextBlock
        {
            Text = point.Car.OverallPosition?.ToString(CultureInfo.InvariantCulture)
                ?? point.Car.RaceNumber?.ToString(CultureInfo.InvariantCulture)
                ?? (point.Index + 1).ToString(CultureInfo.InvariantCulture),
            Foreground = MarkerLabelBrush,
            FontSize = 9,
            FontWeight = FontWeights.SemiBold
        };
        Canvas.SetLeft(label, x + 7);
        Canvas.SetTop(label, y - 7);
        MapCanvas.Children.Add(label);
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

    private void RenderEmptyMap(string message)
    {
        var signature = $"empty|{message}|{MapCanvas.ActualWidth:0}x{MapCanvas.ActualHeight:0}";
        if (signature == _lastMapSignature)
            return;

        _lastMapSignature = signature;
        MapCanvas.Children.Clear();
        MapMessage.Text = message;
        MapMessage.HorizontalAlignment = HorizontalAlignment.Center;
        MapMessage.VerticalAlignment = VerticalAlignment.Center;
        MapMessage.Margin = new Thickness(18);
        MapMessage.Visibility = Visibility.Visible;
    }

    private sealed record MapPoint(CarTelemetry Car, int Index, double X, double Y);
}
