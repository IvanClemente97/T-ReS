using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;
using Microsoft.Win32;
using TReS.Domain;
using TReS.TrackData;

namespace TReS.App;

/// <summary>
/// Lap analysis inside HISTORIAL: race map, throttle/brake/gear charts and
/// lap-vs-lap comparison from the recorded 20 Hz player trace. The map is
/// the same map as live telemetry: same MapViewportTransform uniform scale,
/// same glow + cyan outline style, exact recorded XY — the outline is the
/// player's own recorded trajectory (learned outline), never invented.
/// Cursors A/B follow the selected laps at the shared cursor progress,
/// synced with the charts and with replay playback.
/// </summary>
public partial class HistoryControl
{
    private static readonly Brush MapGlowBrush = Frozen(14, 74, 110);
    private static readonly Brush LapABrush = Frozen(45, 212, 255);
    private static readonly Brush LapBBrush = Frozen(245, 181, 68);

    private async Task LoadLapAnalysisAsync(HistorySessionSummary session)
    {
        _lapSegments = Array.Empty<LapTraceSegment>();
        _traceSamples = Array.Empty<LapTraceSample>();
        if (_client is null || _demoMode)
        {
            RenderLapAnalysis();
            return;
        }
        using var replay = await _client.SessionReplayAsync(session.Id);
        if (replay is not null &&
            replay.RootElement.TryGetProperty("playerSamples", out var samples) &&
            samples.ValueKind == JsonValueKind.Array)
        {
            _traceSamples = samples.EnumerateArray().Select(ParseSample).ToArray();
            _lapSegments = LapTraceAnalysis.SegmentLaps(_traceSamples);
        }
        RenderLapAnalysis();
    }

    // Player sample fields: t, speedKmh, throttle, brake, steering, gear,
    // drs, gLat, gLon, gVert, worldX, worldZ, lapProgress, sector, compound,
    // tyreAgeLaps, fuelKg, lapNumber (appended later; absent in old traces).
    private static LapTraceSample ParseSample(JsonElement s)
    {
        double? Num(int i) => s.GetArrayLength() > i && s[i].ValueKind == JsonValueKind.Number
            ? s[i].GetDouble() : null;
        int? Int(int i) => Num(i) is double v ? (int)Math.Round(v) : null;
        return new LapTraceSample(
            Num(0) ?? 0, Num(1), Num(2), Num(3), Num(4), Int(5),
            Num(6) is double drs ? drs > 0.5 : null,
            Num(10), Num(11), Num(12), Int(13), Int(17));
    }

    private LapTraceSegment? SelectedLap(ComboBox combo) =>
        combo.SelectedItem is LapChoice choice
            ? _lapSegments.FirstOrDefault(l => l.LapNumber == choice.LapNumber)
            : null;

    private sealed record LapChoice(int LapNumber, string Label)
    {
        public override string ToString() => Label;
    }

    private void RenderLapAnalysis()
    {
        _loadingLaps = true;
        try
        {
            var choices = _lapSegments.Select(l => new LapChoice(l.LapNumber,
                $"V{l.LapNumber}{(l.Inferred ? " (inf.)" : string.Empty)} · {l.DurationSeconds:0.000} s")).ToArray();
            LapACombo.ItemsSource = choices;
            LapBCombo.ItemsSource = choices;
            if (choices.Length > 0)
            {
                var complete = _lapSegments.Where(l => l.IsComplete).ToArray();
                var fastest = (complete.Length > 0 ? complete : _lapSegments)
                    .OrderBy(l => l.DurationSeconds).First();
                LapACombo.SelectedItem = choices.First(c => c.LapNumber == fastest.LapNumber);
                var other = (complete.Length > 0 ? complete : _lapSegments)
                    .Where(l => l.LapNumber != fastest.LapNumber)
                    .OrderBy(l => l.DurationSeconds).FirstOrDefault() ?? fastest;
                LapBCombo.SelectedItem = choices.First(c => c.LapNumber == other.LapNumber);
            }
        }
        finally { _loadingLaps = false; }
        DrawLapMap();
        DrawLapChart();
        RenderLapCompare();
    }

    private void OnLapSelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_loadingLaps) return;
        DrawLapMap();
        DrawLapChart();
        RenderLapCompare();
    }

    private void OnLapChartMouseMove(object sender, MouseEventArgs e)
    {
        var width = LapChartCanvas.ActualWidth;
        if (width < 80) return;
        _cursorProgress = Math.Clamp((e.GetPosition(LapChartCanvas).X - 44) / (width - 64), 0, 1);
        DrawLapMap();
        DrawLapChart();
    }

    /// <summary>The MAPA map, reused: same TrackMapStyle background, grid,
    /// glow + cyan closed outline, uniform scale and margin as TIMING/MAPA.
    /// Outline = fastest complete recorded lap trajectory (exact XY), never
    /// the whole session with pit lanes and teleports mixed in.</summary>
    private void DrawLapMap()
    {
        LapMapCanvas.Children.Clear();
        LapMapCanvas.Background = TrackMapStyle.Background;
        var width = LapMapCanvas.ActualWidth;
        var height = LapMapCanvas.ActualHeight;
        var outlineLap = _lapSegments.Where(l => l.IsComplete)
            .OrderBy(l => l.DurationSeconds).FirstOrDefault()
            ?? _lapSegments.OrderByDescending(l => l.Coverage).FirstOrDefault();
        var outline = (outlineLap?.Samples ?? _traceSamples)
            .Where(s => s.WorldX is not null && s.WorldZ is not null)
            .Where((_, i) => i % 2 == 0)
            .Select(s => new TrackCoordinate(s.WorldX!.Value, s.WorldZ!.Value))
            .ToArray();
        if (width < 80 || height < 80 || outline.Length < 2)
        {
            LapMapLabel.Text = _traceSamples.Count == 0
                ? "Sin traza grabada en esta sesión: el mapa necesita posiciones XY grabadas."
                : "Esta traza no trae coordenadas XY: sin mapa exacto, no se inventa.";
            return;
        }
        if (!TrackMapStyle.TryViewport(outline, width, height, out var viewport))
            return;
        TrackMapStyle.AddGrid(LapMapCanvas, width, height);
        TrackMapStyle.AddOutline(LapMapCanvas, viewport, outline, closed: true);

        void Marker(LapTraceSegment? lap, Brush fill, Brush ring, double size, string label)
        {
            if (lap is null) return;
            if (LapTraceAnalysis.PositionAtProgress(lap, _cursorProgress) is not { } pos) return;
            var point = TrackMapStyle.ToCanvas(viewport, new TrackCoordinate(pos.X, pos.Z));
            var dot = new Ellipse
            {
                Width = size, Height = size, Fill = fill,
                Stroke = ring, StrokeThickness = 2.5, IsHitTestVisible = false
            };
            Canvas.SetLeft(dot, point.X - size / 2);
            Canvas.SetTop(dot, point.Y - size / 2);
            LapMapCanvas.Children.Add(dot);
            var text = new TextBlock
            {
                Text = label, Foreground = Brushes.White, FontSize = 10,
                FontWeight = FontWeights.Bold, Width = size,
                TextAlignment = TextAlignment.Center, IsHitTestVisible = false
            };
            Canvas.SetLeft(text, point.X - size / 2);
            Canvas.SetTop(text, point.Y - 7);
            LapMapCanvas.Children.Add(text);
        }
        Marker(SelectedLap(LapBCombo), LapBBrush, TrackMapStyle.Leader, 20, "B");
        Marker(SelectedLap(LapACombo), LapABrush, TrackMapStyle.Player, 24, "A");
        LapMapLabel.Text =
            $"Mismo mapa que MAPA/TIMING · trazado de tu vuelta completa más rápida (XY exacto) · " +
            $"cursor {_cursorProgress * 100:0}% de vuelta · mueve el ratón sobre los gráficos " +
            "o reproduce el replay y los marcadores siguen la vuelta.";
    }

    private void DrawLapChart()
    {
        LapChartCanvas.Children.Clear();
        var width = LapChartCanvas.ActualWidth;
        var height = LapChartCanvas.ActualHeight;
        var a = SelectedLap(LapACombo);
        var b = SelectedLap(LapBCombo);
        if (width < 120 || height < 80 || a is null)
        {
            var label = new TextBlock
            {
                Text = "Sin vueltas con traza para analizar en esta sesión.",
                Foreground = MutedBrush, FontSize = 11
            };
            Canvas.SetLeft(label, 12);
            Canvas.SetTop(label, 12);
            LapChartCanvas.Children.Add(label);
            return;
        }

        double X(double progress) => 44 + progress * (width - 64);
        var lanes = new (string Title, Func<LapTraceSample, double?> Channel, double Min, double Max, Brush BrushA)[]
        {
            ("Velocidad km/h", s => s.SpeedKmh, 0, 360, LapABrush),
            ("Acelerador / freno", s => s.Throttle, 0, 1, GreenBrush),
            ("Marcha", s => s.Gear, 0, 8, LapABrush),
            ("Dirección / DRS", s => s.Steering, -1, 1, LapABrush),
        };
        var laneHeight = (height - 16) / lanes.Length;
        for (var lane = 0; lane < lanes.Length; lane++)
        {
            var top = 8 + lane * laneHeight;
            var (title, channel, min, max, brushA) = lanes[lane];
            var titleBlock = new TextBlock { Text = title, Foreground = MutedBrush, FontSize = 10 };
            Canvas.SetLeft(titleBlock, 44);
            Canvas.SetTop(titleBlock, top);
            LapChartCanvas.Children.Add(titleBlock);
            LapChartCanvas.Children.Add(new Line
            {
                X1 = 44, X2 = width - 20, Y1 = top + laneHeight - 8, Y2 = top + laneHeight - 8,
                Stroke = HistBorderBrush, StrokeThickness = 0.6, Opacity = 0.6
            });

            void Series(LapTraceSegment? lap, Func<LapTraceSample, double?> ch, Brush brush, double thickness)
            {
                if (lap is null) return;
                Point? previous = null;
                for (var i = 0; i <= 200; i++)
                {
                    var progress = i / 200.0;
                    var value = LapTraceAnalysis.ValueAtProgress(lap, progress, ch);
                    if (value is not double v) { previous = null; continue; }
                    var point = new Point(X(progress),
                        top + 14 + (laneHeight - 24) * (1 - Math.Clamp((v - min) / (max - min), 0, 1)));
                    if (previous is Point before)
                        LapChartCanvas.Children.Add(new Line
                        {
                            X1 = before.X, Y1 = before.Y, X2 = point.X, Y2 = point.Y,
                            Stroke = brush, StrokeThickness = thickness, IsHitTestVisible = false
                        });
                    previous = point;
                }
            }
            Series(b, channel, LapBBrush, 1.4);
            Series(a, channel, brushA, 2);
            if (lane == 1)
            {
                Series(b, s => s.Brake, RedBrush, 1.2);
                Series(a, s => s.Brake, RedBrush, 2);
            }
            if (lane == 3)
            {
                Series(a, s => s.Drs == true ? 0.9 : s.Drs == false ? -0.9 : null, GreenBrush, 2);
            }
        }

        // Cursor synced with map markers and replay.
        LapChartCanvas.Children.Add(new Line
        {
            X1 = X(_cursorProgress), X2 = X(_cursorProgress), Y1 = 6, Y2 = height - 8,
            Stroke = TextBrush, StrokeThickness = 1, Opacity = 0.8, IsHitTestVisible = false
        });
        // Sector boundaries from the recorded sector transitions of lap A
        // (real Fuji limits), never assumed thirds of the lap.
        var sectorMarks = new List<(int Sector, double Progress)>();
        if (a is not null)
        {
            int? previousSector = null;
            foreach (var sample in a.Samples)
            {
                if (sample.Sector is int current && sample.LapProgress is double at)
                {
                    if (previousSector is int before && current != before &&
                        current is 2 or 3)
                        sectorMarks.Add((current, at));
                    previousSector = current;
                }
            }
        }
        foreach (var (sector, markProgress) in sectorMarks)
        {
            var x = X(markProgress);
            LapChartCanvas.Children.Add(new Line
            {
                X1 = x, X2 = x, Y1 = 6, Y2 = height - 8,
                Stroke = HistBorderBrush, StrokeThickness = 0.8,
                StrokeDashArray = new DoubleCollection { 4, 3 }, IsHitTestVisible = false
            });
            var label = new TextBlock { Text = $"S{sector}", Foreground = MutedBrush, FontSize = 10 };
            Canvas.SetLeft(label, x + 3);
            Canvas.SetTop(label, 8);
            LapChartCanvas.Children.Add(label);
        }
    }

    private void RenderLapCompare()
    {
        LapComparePanel.Children.Clear();
        var a = SelectedLap(LapACombo);
        var b = SelectedLap(LapBCombo);
        if (a is null)
        {
            LapComparePanel.Children.Add(Muted(
                "Esta sesión no tiene traza por vueltas que comparar. Las sesiones nuevas graban número de vuelta, pedales, marchas y XY."));
            return;
        }
        string Fmt(double? value, string format) => value is double v
            ? v.ToString(format, CultureInfo.InvariantCulture) : "—";
        void Line(string text, Brush brush, bool bold = false) =>
            LapComparePanel.Children.Add(new TextBlock
            {
                Text = text, Foreground = brush, FontSize = bold ? 14 : 12,
                FontWeight = bold ? FontWeights.Bold : FontWeights.Normal,
                TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 6)
            });

        Line($"A · V{a.LapNumber}{(a.Inferred ? " (inferida)" : string.Empty)} — {a.DurationSeconds:0.000} s", LapABrush, true);
        if (b is not null && b.LapNumber != a.LapNumber)
        {
            Line($"B · V{b.LapNumber}{(b.Inferred ? " (inferida)" : string.Empty)} — {b.DurationSeconds:0.000} s", LapBBrush, true);
            var delta = LapTraceAnalysis.DeltaByProgress(a, b);
            Line($"Delta A−B al 25/50/75/100%: {Fmt(delta[25], "+0.000;-0.000")} / {Fmt(delta[50], "+0.000;-0.000")} / " +
                 $"{Fmt(delta[75], "+0.000;-0.000")} / {Fmt(delta[100], "+0.000;-0.000")} s", TextBrush);
            var worst = delta.Select((d, i) => (d, i)).Where(x => x.d is not null)
                .OrderByDescending(x => x.d).FirstOrDefault();
            if (worst.d is double worstDelta)
                Line($"Mayor pérdida de A frente a B: {worstDelta:+0.000;-0.000} s al {worst.i}% de la vuelta.", AmberBrush);
        }
        Line($"Vel. máx A {Fmt(a.MaxSpeedKmh, "0")} km/h" +
             (b is null ? string.Empty : $" · B {Fmt(b.MaxSpeedKmh, "0")} km/h"), TextBrush);
        Line($"Cambios de marcha A {a.GearChanges}" + (b is null ? string.Empty : $" · B {b.GearChanges}"), TextBrush);
        Line($"A fondo A {Fmt(a.FullThrottlePercent, "0")}%" + (b is null ? string.Empty : $" · B {Fmt(b.FullThrottlePercent, "0")}%") +
             $" · frenando A {Fmt(a.BrakingPercent, "0")}%" + (b is null ? string.Empty : $" · B {Fmt(b.BrakingPercent, "0")}%"), TextBrush);

        var laps = PlayerLapRecords();
        var (optimal, best, bestLap) = LapTraceAnalysis.OptimalAndBest(laps);
        Line($"Mejor vuelta: {FormatLapMs(best)}" + (bestLap is int n ? $" (V{n})" : string.Empty), GreenBrush, true);
        Line($"Óptima teórica (mejores sectores): {FormatLapMs(optimal)}" +
             (optimal is int o && best is int bb ? $" · {(bb - o) / 1000.0:0.000} s por recoger" : string.Empty),
            CyanBrush, true);
        if (a.Inferred)
            Line("Vueltas inferidas por progreso: esta sesión se grabó antes de guardar el número de vuelta.", MutedBrush);
    }

    private List<(int, int?, int?, int?, int?, bool?)> PlayerLapRecords()
    {
        var result = new List<(int, int?, int?, int?, int?, bool?)>();
        if (_detail is null) return result;
        var root = _detail.RootElement;
        string? playerId = null;
        foreach (var participant in root.GetProperty("participants").EnumerateArray())
            if (participant.GetProperty("isPlayer").GetBoolean())
                playerId = participant.GetProperty("id").GetString();
        foreach (var lap in root.GetProperty("laps").EnumerateArray())
        {
            if (lap.GetProperty("participantId").GetString() != playerId) continue;
            result.Add((lap.GetProperty("lapNumber").GetInt32(),
                HistoryClient.NullableInt(lap, "lapMs"),
                HistoryClient.NullableInt(lap, "sector1Ms"),
                HistoryClient.NullableInt(lap, "sector2Ms"),
                HistoryClient.NullableInt(lap, "sector3Ms"),
                lap.TryGetProperty("valid", out var valid) && valid.ValueKind != JsonValueKind.Null
                    ? valid.GetBoolean() : null));
        }
        return result;
    }

    private void OnExportComparisonClicked(object sender, RoutedEventArgs e)
    {
        var a = SelectedLap(LapACombo);
        var b = SelectedLap(LapBCombo);
        if (a is null) return;
        var dialog = new SaveFileDialog
        {
            FileName = $"tres-comparativa-V{a.LapNumber}-V{b?.LapNumber}.csv",
            Filter = "CSV (*.csv)|*.csv"
        };
        if (dialog.ShowDialog() != true) return;
        var builder = new StringBuilder();
        builder.AppendLine("progreso;delta_a_b_s;vel_a;vel_b;gas_a;gas_b;freno_a;freno_b;marcha_a;marcha_b;direccion_a;direccion_b;drs_a;drs_b");
        var delta = b is null ? null : LapTraceAnalysis.DeltaByProgress(a, b, 200);
        string Cell(double? v) => v is double value
            ? value.ToString("0.000", CultureInfo.InvariantCulture) : string.Empty;
        for (var i = 0; i <= 200; i++)
        {
            var progress = i / 200.0;
            double? V(LapTraceSegment? lap, Func<LapTraceSample, double?> ch) =>
                lap is null ? null : LapTraceAnalysis.ValueAtProgress(lap, progress, ch);
            builder.AppendLine(string.Join(";",
                Cell(progress), Cell(delta?[i]),
                Cell(V(a, s => s.SpeedKmh)), Cell(V(b, s => s.SpeedKmh)),
                Cell(V(a, s => s.Throttle)), Cell(V(b, s => s.Throttle)),
                Cell(V(a, s => s.Brake)), Cell(V(b, s => s.Brake)),
                Cell(V(a, s => s.Gear)), Cell(V(b, s => s.Gear)),
                Cell(V(a, s => s.Steering)), Cell(V(b, s => s.Steering)),
                Cell(V(a, s => s.Drs == true ? 1 : s.Drs == false ? 0 : null)),
                Cell(V(b, s => s.Drs == true ? 1 : s.Drs == false ? 0 : null))));
        }
        File.WriteAllText(dialog.FileName, builder.ToString(), Encoding.UTF8);
        HistoryStatusLabel.Text = $"Comparativa CSV exportada: {dialog.FileName}";
    }

    /// <summary>Demo trace for screenshot mode, clearly example data.</summary>
    private void LoadDemoLapAnalysis()
    {
        var samples = new List<LapTraceSample>();
        for (var lap = 1; lap <= 3; lap++)
        {
            var duration = lap == 2 ? 81.4 : 82.6;
            for (var i = 0; i <= 200; i++)
            {
                var progress = i / 200.0;
                var angle = progress * Math.PI * 2;
                var radius = 700 + 260 * Math.Sin(angle * 3);
                var braking = Math.Sin(angle * 5) > 0.82;
                samples.Add(new LapTraceSample(
                    (lap - 1) * 90 + duration * progress,
                    braking ? 95 : 285 - 60 * Math.Abs(Math.Sin(angle * 5)),
                    braking ? 0 : 1, braking ? 0.95 : 0,
                    Math.Sin(angle * 5) * 0.7, braking ? 3 : 7,
                    progress is > 0.42 and < 0.55,
                    Math.Cos(angle) * radius, Math.Sin(angle) * radius * 0.72,
                    progress, progress < 0.34 ? 1 : progress < 0.67 ? 2 : 3, lap));
            }
        }
        _traceSamples = samples;
        _lapSegments = LapTraceAnalysis.SegmentLaps(samples);
        RenderLapAnalysis();
    }
}
