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
using System.Windows.Media;
using System.Windows.Shapes;
using System.Windows.Threading;
using Microsoft.Win32;
using TReS.Domain;
using TReS.TrackData;

namespace TReS.App;

/// <summary>
/// HISTORIAL tab, layout per the approved mockup: saved sessions on the
/// left, final classification + pace chart + events in the centre, your
/// race + setup changes + comparison on the right. Data comes from the
/// local Node.js sidecar; demo data only in screenshot mode, badged.
/// </summary>
public partial class HistoryControl : UserControl
{
    private static readonly Brush TextBrush = Frozen(230, 240, 250);
    private static readonly Brush MutedBrush = Frozen(157, 180, 204);
    private static readonly Brush CyanBrush = Frozen(45, 212, 255);
    private static readonly Brush GreenBrush = Frozen(74, 222, 128);
    private static readonly Brush AmberBrush = Frozen(245, 181, 68);
    private static readonly Brush RedBrush = Frozen(248, 113, 113);
    private static readonly Brush CardBrush = Frozen(15, 36, 61);
    private static readonly Brush SelectedBrush = Frozen(14, 58, 86);
    private static readonly Brush HistBorderBrush = Frozen(36, 86, 125);

    private HistoryClient? _client;
    private IReadOnlyList<HistorySessionSummary> _sessions = Array.Empty<HistorySessionSummary>();
    private HistorySessionSummary? _selected;
    private JsonDocument? _detail;
    private bool _demoMode;
    private JsonDocument? _replay;
    private readonly DispatcherTimer _replayTimer = new() { Interval = TimeSpan.FromMilliseconds(100) };
    private double _replayTime;
    private double _replayDuration;
    private double _replaySpeed = 1;
    private bool _replaySeeking;
    private IReadOnlyList<LapTraceSegment> _lapSegments = Array.Empty<LapTraceSegment>();
    private IReadOnlyList<LapTraceSample> _traceSamples = Array.Empty<LapTraceSample>();
    private double _cursorProgress;
    private bool _loadingLaps;

    public HistoryControl()
    {
        InitializeComponent();
        PaceCanvas.SizeChanged += (_, _) => DrawPace();
        LapMapCanvas.SizeChanged += (_, _) => DrawLapMap();
        LapChartCanvas.SizeChanged += (_, _) => DrawLapChart();
        LapChartCanvas.MouseMove += OnLapChartMouseMove;
        _replayTimer.Tick += (_, _) => AdvanceReplay();
    }

    private static Brush Frozen(byte r, byte g, byte b)
    {
        var brush = new SolidColorBrush(Color.FromRgb(r, g, b));
        brush.Freeze();
        return brush;
    }

    public void Attach(HistoryClient client) => _client = client;

    public async Task RefreshAsync()
    {
        if (_demoMode)
            return;
        if (_client is null)
        {
            HistoryStatusLabel.Text = "Historial no disponible: sin cliente.";
            return;
        }

        _sessions = await _client.ListSessionsAsync();
        RenderSessionList();
        if (_sessions.Count == 0)
        {
            HistoryStatusLabel.Text = _client.IsAvailable
                ? "Aún no hay sesiones guardadas: juega una y se grabará sola."
                : $"Historial no disponible: {_client.UnavailableReason}. " +
                  "La telemetría en vivo sigue funcionando.";
            RenderEmptyDetail();
            return;
        }

        var totalBytes = _sessions.Sum(s => s.SizeBytes);
        HistoryStatusLabel.Text =
            $"{_sessions.Count} sesiones · {FormatBytes(totalBytes)} en disco · local (Node.js + SQLite)\n" +
            "★ Favorita: sesión protegida de la retención automática.";
        var target = _selected is not null
            ? _sessions.FirstOrDefault(s => s.Id == _selected.Id) ?? _sessions[0]
            : _sessions[0];
        await SelectAsync(target);
    }

    private void RenderSessionList()
    {
        SessionListPanel.Children.Clear();
        SessionCountChip.Text = $"● {_sessions.Count} sesiones";
        foreach (var session in _sessions)
        {
            var selected = _selected?.Id == session.Id;
            var card = new Border
            {
                Background = selected ? SelectedBrush : CardBrush,
                BorderBrush = selected ? CyanBrush : HistBorderBrush,
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(8),
                Padding = new Thickness(12, 9, 12, 9),
                Margin = new Thickness(0, 0, 0, 8),
                Cursor = System.Windows.Input.Cursors.Hand
            };
            var grid = new Grid();
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            var left = new StackPanel();
            left.Children.Add(new TextBlock
            {
                Text = session.StartedAt.ToLocalTime().ToString("d MMM", CultureInfo.GetCultureInfo("es-ES")),
                Foreground = CyanBrush, FontSize = 11
            });
            left.Children.Add(new TextBlock
            {
                Text = session.Track ?? "Circuito desconocido",
                Foreground = TextBrush, FontSize = 19, FontWeight = FontWeights.Bold
            });
            left.Children.Add(new TextBlock
            {
                Text = $"{session.Detail ?? session.SessionType ?? "Sesión"}" +
                       (session.Complete ? string.Empty : " · incompleta") +
                       (session.Official ? " · oficial" : string.Empty),
                Foreground = MutedBrush, FontSize = 11
            });
            Grid.SetColumn(left, 0);
            grid.Children.Add(left);

            var right = new StackPanel { HorizontalAlignment = HorizontalAlignment.Right };
            var positionRow = new StackPanel { Orientation = Orientation.Horizontal };
            positionRow.Children.Add(new Border
            {
                BorderBrush = CyanBrush, BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(5), Padding = new Thickness(7, 1, 7, 1),
                Child = new TextBlock
                {
                    Text = session.PlayerPosition is int pos ? $"P{pos}" : "P—",
                    Foreground = TextBrush, FontSize = 17, FontWeight = FontWeights.Bold
                }
            });
            var star = new Button
            {
                Content = session.Favorite ? "★" : "☆",
                Foreground = session.Favorite ? AmberBrush : MutedBrush,
                Background = Brushes.Transparent, BorderThickness = new Thickness(0),
                FontSize = 17, Margin = new Thickness(6, 0, 0, 0), Cursor = System.Windows.Input.Cursors.Hand,
                ToolTip = "Favorita: protegida de la retención automática"
            };
            var captured = session;
            star.Click += async (_, e) =>
            {
                e.Handled = true;
                if (_client is not null && !_demoMode)
                {
                    await _client.SetFavoriteAsync(captured.Id, !captured.Favorite);
                    await RefreshAsync();
                }
            };
            positionRow.Children.Add(star);
            right.Children.Add(positionRow);
            right.Children.Add(new TextBlock
            {
                Text = FormatLapMs(session.PlayerBestLapMs),
                Foreground = TextBrush, FontSize = 13, HorizontalAlignment = HorizontalAlignment.Right
            });
            right.Children.Add(new TextBlock
            {
                Text = FormatBytes(session.SizeBytes),
                Foreground = CyanBrush, FontSize = 11, HorizontalAlignment = HorizontalAlignment.Right
            });
            Grid.SetColumn(right, 1);
            grid.Children.Add(right);
            card.Child = grid;
            card.MouseLeftButtonUp += async (_, _) => await SelectAsync(captured);
            SessionListPanel.Children.Add(card);
        }
    }

    private async Task SelectAsync(HistorySessionSummary session)
    {
        StopReplay(clear: true);
        _selected = session;
        RenderSessionList();
        if (_demoMode)
        {
            RenderDetail(_detail);
            return;
        }

        if (_client is null)
            return;
        _detail?.Dispose();
        _detail = await _client.SessionDetailAsync(session.Id);
        RenderDetail(_detail);
        await LoadLapAnalysisAsync(session);
        await LoadCircuitStatsAsync(session);
    }

    private void RenderEmptyDetail()
    {
        FinalTitle.Text = "🏆  CLASIFICACIÓN FINAL";
        FinalPlayerChip.Text = string.Empty;
        FinalPanel.Children.Clear();
        FinalPanel.Children.Add(Muted("Sin sesión seleccionada."));
        EventsPanel.Children.Clear();
        PlayerSummaryPanel.Children.Clear();
        PlayerSummaryPanel.Children.Add(Muted("—"));
        SetupPanel.Children.Clear();
        SetupPanel.Children.Add(Muted("—"));
        CompareLabel.Text = string.Empty;
        BestSectorsLabel.Text = string.Empty;
        DrawPace();
    }

    private void RenderDetail(JsonDocument? detail)
    {
        if (_selected is null || detail is null)
        {
            RenderEmptyDetail();
            if (_selected is not null)
                HistoryStatusLabel.Text = $"Historial no disponible: {_client?.UnavailableReason}";
            return;
        }

        var root = detail.RootElement;
        var session = _selected;
        FinalTitle.Text = $"🏆  CLASIFICACIÓN FINAL · {(session.Track ?? "—").ToUpperInvariant()}" +
                          (session.Official ? string.Empty : "  (última conocida, no oficial)");
        FinalPlayerChip.Text = session.PlayerName is null
            ? string.Empty
            : $"● {session.PlayerName} · Nº{session.PlayerNumber?.ToString(CultureInfo.InvariantCulture) ?? "—"}";
        PlayerChip.Text = FinalPlayerChip.Text;

        RenderFinal(root);
        RenderEvents(root);
        RenderPlayerSummary(root);
        RenderSetup(root);
        DrawPace();
    }

    private void RenderFinal(JsonElement root)
    {
        FinalPanel.Children.Clear();
        FinalPanel.Children.Add(Row(new[] { "Pos", "Piloto", "Gap", "Paradas", "Mejor vuelta" },
            MutedBrush, bold: false, header: true));
        var final = root.GetProperty("finalClassification");
        if (final.GetArrayLength() > 0)
        {
            double? leaderTime = null;
            foreach (var entry in final.EnumerateArray())
            {
                var isPlayer = entry.GetProperty("isPlayer").GetBoolean();
                var total = HistoryClient.NullableDouble(entry, "totalRaceTime");
                leaderTime ??= total;
                var gap = entry.GetProperty("position").GetInt32() == 1
                    ? "—"
                    : HistoryClient.NullableInt(entry, "lapsBehind") is int lapsBehind and > 0
                        ? $"+{lapsBehind} vuelta{(lapsBehind == 1 ? string.Empty : "s")}"
                        : HistoryClient.NullableDouble(entry, "gapSeconds") is double gapSeconds
                            ? $"+{gapSeconds:0.000}"
                            : total is double value && leaderTime is double leader && value >= leader
                                ? $"+{value - leader:0.000}"
                                : "—";
                var name = HistoryClient.NullableString(entry, "name") ?? "—";
                var vehicleClass = HistoryClient.NullableString(entry, "vehicleClass");
                FinalPanel.Children.Add(Row(new[]
                {
                    $"{entry.GetProperty("position").GetInt32()}",
                    $"{HistoryClient.NullableInt(entry, "raceNumber")?.ToString(CultureInfo.InvariantCulture) ?? "—"}  {Code(name)}  {name}" +
                    (vehicleClass is null ? string.Empty : $"  [{vehicleClass}]") +
                    (isPlayer ? "  TÚ" : string.Empty),
                    gap,
                    $"{HistoryClient.NullableInt(entry, "pitStops")?.ToString(CultureInfo.InvariantCulture) ?? "—"}",
                    FormatLapMs(HistoryClient.NullableInt(entry, "bestLapMs"))
                }, isPlayer ? CyanBrush : TextBrush, bold: isPlayer,
                    highlight: isPlayer,
                    teamColor: HistoryClient.NullableString(entry, "teamColor")));
            }

            return;
        }

        // No official classification: last known order from laps/participants.
        var participants = root.GetProperty("participants");
        var laps = root.GetProperty("laps");
        var bestByParticipant = new Dictionary<string, int>();
        foreach (var lap in laps.EnumerateArray())
        {
            var id = lap.GetProperty("participantId").GetString() ?? string.Empty;
            if (HistoryClient.NullableInt(lap, "lapMs") is int lapMs &&
                (!bestByParticipant.TryGetValue(id, out var current) || lapMs < current))
                bestByParticipant[id] = lapMs;
        }

        var ordered = participants.EnumerateArray()
            .OrderBy(p => bestByParticipant.GetValueOrDefault(p.GetProperty("id").GetString() ?? string.Empty, int.MaxValue))
            .ToArray();
        if (ordered.Length == 0)
        {
            FinalPanel.Children.Add(Muted("Sin clasificación guardada para esta sesión."));
            return;
        }

        var leaderBest = bestByParticipant.Values.DefaultIfEmpty(0).Min();
        for (var i = 0; i < ordered.Length; i++)
        {
            var participant = ordered[i];
            var id = participant.GetProperty("id").GetString() ?? string.Empty;
            var best = bestByParticipant.TryGetValue(id, out var value) ? value : (int?)null;
            var isPlayer = participant.GetProperty("isPlayer").GetBoolean();
            var name = HistoryClient.NullableString(participant, "name") ?? "—";
            FinalPanel.Children.Add(Row(new[]
            {
                $"{i + 1}",
                $"{HistoryClient.NullableInt(participant, "raceNumber")?.ToString(CultureInfo.InvariantCulture) ?? "—"}  {Code(name)}  {name}" +
                (isPlayer ? "  TÚ" : string.Empty),
                best is int bestMs && leaderBest > 0 && bestMs > leaderBest
                    ? $"+{(bestMs - leaderBest) / 1000.0:0.000}" : "—",
                "—",
                FormatLapMs(best)
            }, isPlayer ? CyanBrush : TextBrush, bold: isPlayer, highlight: isPlayer,
                teamColor: HistoryClient.NullableString(participant, "teamColor")));
        }
    }

    private void RenderEvents(JsonElement root)
    {
        EventsPanel.Children.Clear();
        var events = root.GetProperty("events");
        if (events.GetArrayLength() == 0)
        {
            EventsPanel.Children.Add(Muted("Sin eventos registrados en esta sesión."));
            return;
        }

        foreach (var sessionEvent in events.EnumerateArray())
        {
            var code = HistoryClient.NullableString(sessionEvent, "code") ?? string.Empty;
            var icon = code switch
            {
                "SCAR" => "⚠", "PENA" => "⚖", "FTLP" => "⚑", "LGOT" or "SSTA" => "🏁",
                "RDFL" => "🚩", "CHQF" => "🏁", "RTMT" => "✖", _ => "•"
            };
            var lap = HistoryClient.NullableInt(sessionEvent, "lapNumber");
            var detail = HistoryClient.NullableString(sessionEvent, "detail");
            var card = new Border
            {
                Background = CardBrush, BorderBrush = HistBorderBrush, BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(6), Padding = new Thickness(10, 6, 10, 6),
                Margin = new Thickness(0, 0, 8, 8)
            };
            var stack = new StackPanel();
            stack.Children.Add(new TextBlock
            {
                Text = $"{icon} {HistoryClient.NullableString(sessionEvent, "label") ?? code}",
                Foreground = code == "SCAR" ? AmberBrush : TextBrush,
                FontSize = 12, FontWeight = FontWeights.Bold
            });
            stack.Children.Add(new TextBlock
            {
                Text = string.Join(" · ", new[]
                {
                    lap is int lapNumber ? $"V{lapNumber}" : null,
                    detail,
                    HistoryClient.NullableDouble(sessionEvent, "sessionTime") is double time
                        ? FormatClock(time) : null
                }.Where(part => !string.IsNullOrWhiteSpace(part))),
                Foreground = MutedBrush, FontSize = 11
            });
            card.Child = stack;
            EventsPanel.Children.Add(card);
        }
    }

    private List<(int Lap, int LapMs, string? Compound)> PlayerLaps()
    {
        var result = new List<(int, int, string?)>();
        if (_detail is null)
            return result;
        var root = _detail.RootElement;
        string? playerId = null;
        foreach (var participant in root.GetProperty("participants").EnumerateArray())
        {
            if (participant.GetProperty("isPlayer").GetBoolean())
                playerId = participant.GetProperty("id").GetString();
        }

        foreach (var lap in root.GetProperty("laps").EnumerateArray())
        {
            if (lap.GetProperty("participantId").GetString() != playerId)
                continue;
            if (HistoryClient.NullableInt(lap, "lapMs") is int lapMs)
                result.Add((lap.GetProperty("lapNumber").GetInt32(), lapMs,
                    HistoryClient.NullableString(lap, "compound")));
        }

        return result.OrderBy(lap => lap.Item1).ToList();
    }

    private void RenderPlayerSummary(JsonElement root)
    {
        PlayerSummaryPanel.Children.Clear();
        var session = _selected!;
        var laps = PlayerLaps();
        var best = laps.Count == 0 ? session.PlayerBestLapMs : laps.Min(lap => lap.LapMs);
        var bestLapNumber = laps.Count == 0 ? (int?)null : laps.MinBy(lap => lap.LapMs).Lap;
        var average = laps.Count == 0 ? (double?)null : laps.Average(lap => lap.LapMs);
        PaceAverageLabel.Text = average is double avg
            ? $"● Blando (S)  ● Medio (M)   Media: {FormatLapMs((int)avg)}"
            : string.Empty;

        var finalPlayer = root.GetProperty("finalClassification").EnumerateArray()
            .FirstOrDefault(entry => entry.GetProperty("isPlayer").GetBoolean());
        var points = finalPlayer.ValueKind == JsonValueKind.Object
            ? HistoryClient.NullableInt(finalPlayer, "points") : null;
        var pitStops = finalPlayer.ValueKind == JsonValueKind.Object
            ? HistoryClient.NullableInt(finalPlayer, "pitStops") : null;
        var lastCompound = laps.LastOrDefault().Compound;

        var grid = new Grid();
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        var position = new StackPanel { Margin = new Thickness(0, 0, 18, 0) };
        position.Children.Add(new TextBlock
        {
            Text = session.PlayerPosition is int pos ? $"P{pos}" : "P—",
            Foreground = TextBrush, FontSize = 52, FontWeight = FontWeights.Bold
        });
        position.Children.Add(new TextBlock { Text = "Posición final", Foreground = MutedBrush, FontSize = 11 });
        Grid.SetColumn(position, 0);
        grid.Children.Add(position);

        var stats = new StackPanel();
        stats.Children.Add(StatRow("Mejor vuelta",
            $"{FormatLapMs(best)}" + (bestLapNumber is int number ? $"  V{number}" : string.Empty), GreenBrush));
        stats.Children.Add(StatRow("Ritmo medio",
            average is double averageMs ? $"{FormatLapMs((int)averageMs)} · {laps.Count} vueltas" : "—", TextBrush));
        stats.Children.Add(StatRow("Paradas",
            pitStops?.ToString(CultureInfo.InvariantCulture) ?? "—", TextBrush));
        stats.Children.Add(StatRow("Compuesto final", lastCompound ?? "—", TextBrush));
        if (points is int scored)
            stats.Children.Add(StatRow("Puntos", $"{scored}", CyanBrush));
        Grid.SetColumn(stats, 1);
        grid.Children.Add(stats);
        PlayerSummaryPanel.Children.Add(grid);
    }

    private void RenderSetup(JsonElement root)
    {
        SetupPanel.Children.Clear();
        var changes = root.GetProperty("setupChanges");
        SetupChangeCountChip.Text = $"● {changes.GetArrayLength()} cambios";
        if (root.TryGetProperty("meta", out var meta) &&
            meta.TryGetProperty("playerSetup", out var setup))
        {
            SetupPanel.Children.Add(Muted(
                $"Setup final: alerón {Int(setup, "frontWing")}/{Int(setup, "rearWing")} · " +
                $"diferencial {Int(setup, "diffOn")}/{Int(setup, "diffOff")} · " +
                $"altura {Int(setup, "frontHeight")}/{Int(setup, "rearHeight")} · " +
                $"frenos {Int(setup, "brakePressure")}%/{Int(setup, "brakeBias")}%"));
        }

        if (changes.GetArrayLength() == 0)
        {
            SetupPanel.Children.Add(Muted("Sin cambios de setup detectados en esta sesión."));
        }

        foreach (var change in changes.EnumerateArray())
        {
            var verdict = HistoryClient.NullableString(change, "verdict");
            var improved = verdict?.StartsWith("Mejora", StringComparison.Ordinal) == true;
            var card = new Border
            {
                Background = CardBrush, BorderBrush = HistBorderBrush, BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(6), Padding = new Thickness(10, 7, 10, 7),
                Margin = new Thickness(0, 8, 0, 0)
            };
            var stack = new StackPanel();
            stack.Children.Add(new TextBlock
            {
                Text = $"{(verdict is null ? "•" : improved ? "✓" : "✖")} {HistoryClient.NullableString(change, "field") ?? "Ajuste"}",
                Foreground = verdict is null ? TextBrush : improved ? GreenBrush : RedBrush,
                FontSize = 13, FontWeight = FontWeights.Bold
            });
            stack.Children.Add(new TextBlock
            {
                Text = $"{HistoryClient.NullableString(change, "before") ?? "—"} → " +
                       $"{HistoryClient.NullableString(change, "after") ?? "—"}" +
                       (verdict is null ? " · sin veredicto aún" : $" · {verdict}"),
                Foreground = MutedBrush, FontSize = 11
            });
            card.Child = stack;
            SetupPanel.Children.Add(card);
        }

        var notes = root.GetProperty("notes");
        foreach (var note in notes.EnumerateArray())
        {
            SetupPanel.Children.Add(new TextBlock
            {
                Text = $"🎧 {HistoryClient.NullableString(note, "text")}",
                Foreground = MutedBrush, FontSize = 11, TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(0, 8, 0, 0)
            });
        }
    }

    private async Task LoadCircuitStatsAsync(HistorySessionSummary session)
    {
        if (_client is null || session.Track is null)
            return;
        using var stats = await _client.CircuitStatsAsync(
            session.Simulator, session.Track, session.SessionType ?? string.Empty, session.Id);
        if (stats is null)
            return;
        var best = stats.RootElement.GetProperty("bestSectors");
        BestSectorsLabel.Text =
            $"Mejores sectores en {session.Track}:  " +
            $"S1 {FormatSectorMs(HistoryClient.NullableInt(best, "s1"))} · " +
            $"S2 {FormatSectorMs(HistoryClient.NullableInt(best, "s2"))} · " +
            $"S3 {FormatSectorMs(HistoryClient.NullableInt(best, "s3"))}";
        var previous = stats.RootElement.GetProperty("previous");
        CompareLabel.Text = previous.ValueKind == JsonValueKind.Object
            ? $"Anterior en {session.Track}: P{HistoryClient.NullableInt(previous, "playerPosition")?.ToString(CultureInfo.InvariantCulture) ?? "—"} · " +
              $"mejor {FormatLapMs(HistoryClient.NullableInt(previous, "playerBestLapMs"))}"
            : $"Sin sesión anterior en {session.Track} para comparar.";
        _circuitBestLapMs = HistoryClient.NullableInt(best, "bestLapMs");
        _previousBestLapMs = previous.ValueKind == JsonValueKind.Object
            ? HistoryClient.NullableInt(previous, "playerBestLapMs") : null;
    }

    private int? _circuitBestLapMs;
    private int? _previousBestLapMs;

    private void OnComparePreviousClicked(object sender, RoutedEventArgs e)
    {
        if (_selected?.PlayerBestLapMs is int current && _previousBestLapMs is int previous)
        {
            var delta = (current - previous) / 1000.0;
            CompareLabel.Text =
                $"Tu mejor vuelta {FormatLapMs(current)} vs anterior {FormatLapMs(previous)}: " +
                (delta <= 0 ? $"{delta:0.000} s (mejor)" : $"+{delta:0.000} s (peor)");
        }
        else
        {
            CompareLabel.Text = "Sin carrera anterior en este circuito para comparar todavía.";
        }
    }

    private void OnCompareBestClicked(object sender, RoutedEventArgs e)
    {
        if (_selected?.PlayerBestLapMs is int current && _circuitBestLapMs is int best)
        {
            var delta = (current - best) / 1000.0;
            CompareLabel.Text =
                $"Tu mejor vuelta {FormatLapMs(current)} vs mejor histórica {FormatLapMs(best)}: " +
                (delta <= 0 ? "es tu mejor vuelta en el circuito" : $"+{delta:0.000} s");
        }
        else
        {
            CompareLabel.Text = "Aún no hay mejor vuelta histórica en este circuito.";
        }
    }

    private void DrawPace()
    {
        PaceCanvas.Children.Clear();
        var laps = PlayerLaps();
        var width = PaceCanvas.ActualWidth;
        var height = PaceCanvas.ActualHeight;
        if (laps.Count == 0 || width < 60 || height < 60)
        {
            var label = new TextBlock
            {
                Text = "Sin vueltas guardadas para graficar.",
                Foreground = MutedBrush, FontSize = 11
            };
            Canvas.SetLeft(label, 12);
            Canvas.SetTop(label, 12);
            PaceCanvas.Children.Add(label);
            return;
        }

        var min = laps.Min(lap => lap.LapMs);
        var max = laps.Max(lap => lap.LapMs);
        var pad = Math.Max(500, (max - min) / 6);
        min -= pad;
        max += pad;
        double X(int lap) => 44 + (width - 64) * (laps.Count == 1 ? 0.5 : (double)(lap - laps[0].Lap) / Math.Max(1, laps[^1].Lap - laps[0].Lap));
        double Y(int lapMs) => 14 + (height - 44) * (1 - (double)(lapMs - min) / Math.Max(1, max - min));

        for (var i = 0; i <= 4; i++)
        {
            var value = min + (max - min) * i / 4;
            var y = Y(value);
            PaceCanvas.Children.Add(new Line
            {
                X1 = 44, X2 = width - 20, Y1 = y, Y2 = y,
                Stroke = HistBorderBrush, StrokeThickness = 0.6, Opacity = 0.6
            });
            var label = new TextBlock
            {
                Text = FormatLapMs(value), Foreground = MutedBrush, FontSize = 10
            };
            Canvas.SetLeft(label, 2);
            Canvas.SetTop(label, y - 7);
            PaceCanvas.Children.Add(label);
        }

        // Pit stop markers: compound change between consecutive laps.
        for (var i = 1; i < laps.Count; i++)
        {
            if (laps[i].Compound is not null && laps[i - 1].Compound is not null &&
                laps[i].Compound != laps[i - 1].Compound)
            {
                var x = X(laps[i].Lap);
                PaceCanvas.Children.Add(new Line
                {
                    X1 = x, X2 = x, Y1 = 14, Y2 = height - 30,
                    Stroke = RedBrush, StrokeThickness = 1,
                    StrokeDashArray = new DoubleCollection { 4, 3 }
                });
                var label = new TextBlock
                {
                    Text = $"🔧 Parada V{laps[i].Lap}", Foreground = RedBrush, FontSize = 10
                };
                Canvas.SetLeft(label, Math.Min(x + 4, width - 90));
                Canvas.SetTop(label, 16);
                PaceCanvas.Children.Add(label);
            }
        }

        for (var i = 1; i < laps.Count; i++)
        {
            PaceCanvas.Children.Add(new Line
            {
                X1 = X(laps[i - 1].Lap), Y1 = Y(laps[i - 1].LapMs),
                X2 = X(laps[i].Lap), Y2 = Y(laps[i].LapMs),
                Stroke = laps[i].Compound == "Medio" ? AmberBrush : CyanBrush,
                StrokeThickness = 2
            });
        }

        var bestLap = laps.MinBy(lap => lap.LapMs);
        var dot = new Ellipse { Width = 10, Height = 10, Fill = GreenBrush };
        Canvas.SetLeft(dot, X(bestLap.Lap) - 5);
        Canvas.SetTop(dot, Y(bestLap.LapMs) - 5);
        PaceCanvas.Children.Add(dot);
        var bestLabel = new TextBlock
        {
            Text = $"Vuelta rápida V{bestLap.Lap} {FormatLapMs(bestLap.LapMs)}",
            Foreground = GreenBrush, FontSize = 10, FontWeight = FontWeights.Bold
        };
        Canvas.SetLeft(bestLabel, Math.Max(46, Math.Min(X(bestLap.Lap) - 40, width - 170)));
        Canvas.SetTop(bestLabel, Math.Max(16, Y(bestLap.LapMs) - 24));
        PaceCanvas.Children.Add(bestLabel);

        foreach (var lap in laps.Where((_, index) => index % Math.Max(1, laps.Count / 6) == 0))
        {
            var label = new TextBlock { Text = $"V{lap.Lap}", Foreground = MutedBrush, FontSize = 10 };
            Canvas.SetLeft(label, X(lap.Lap) - 8);
            Canvas.SetTop(label, height - 24);
            PaceCanvas.Children.Add(label);
        }
    }

    private async void OnRefreshClicked(object sender, RoutedEventArgs e) => await RefreshAsync();

    private async void OnDeleteClicked(object sender, RoutedEventArgs e)
    {
        if (_selected is null || _client is null || _demoMode)
            return;
        var answer = MessageBox.Show(
            $"Se borrará la sesión de {_selected.Track} del {_selected.StartedAt.ToLocalTime():d MMM} " +
            "y toda su telemetría guardada.\n\n¿Borrarla?",
            "Borrar sesión del historial", MessageBoxButton.YesNo, MessageBoxImage.Question);
        if (answer != MessageBoxResult.Yes)
            return;
        await _client.DeleteAsync(_selected.Id);
        _selected = null;
        await RefreshAsync();
    }

    private void OnExportClicked(object sender, RoutedEventArgs e)
    {
        if (_selected is null || _detail is null)
            return;
        var dialog = new SaveFileDialog
        {
            FileName = $"tres-historial-{_selected.Track}-{_selected.StartedAt:yyyyMMdd-HHmm}.csv",
            Filter = "CSV (*.csv)|*.csv"
        };
        if (dialog.ShowDialog() != true)
            return;
        var builder = new StringBuilder();
        builder.AppendLine("participante;vuelta;tiempo_ms;sector1_ms;sector2_ms;sector3_ms;valida;compuesto");
        foreach (var lap in _detail.RootElement.GetProperty("laps").EnumerateArray())
        {
            builder.AppendLine(string.Join(";",
                lap.GetProperty("participantId").GetString(),
                lap.GetProperty("lapNumber").GetInt32(),
                HistoryClient.NullableInt(lap, "lapMs"),
                HistoryClient.NullableInt(lap, "sector1Ms"),
                HistoryClient.NullableInt(lap, "sector2Ms"),
                HistoryClient.NullableInt(lap, "sector3Ms"),
                lap.TryGetProperty("valid", out var valid) && valid.ValueKind != JsonValueKind.Null
                    ? valid.GetBoolean() : string.Empty,
                HistoryClient.NullableString(lap, "compound")));
        }

        File.WriteAllText(dialog.FileName, builder.ToString(), Encoding.UTF8);
        HistoryStatusLabel.Text = $"CSV exportado: {dialog.FileName}";
    }

    private async void OnExportJsonClicked(object sender, RoutedEventArgs e)
    {
        if (_selected is null || _client is null || _demoMode)
            return;
        var json = await _client.ExportSessionJsonAsync(_selected.Id);
        if (json is null)
        {
            HistoryStatusLabel.Text = $"Exportación JSON no disponible: {_client.UnavailableReason}";
            return;
        }
        var dialog = new SaveFileDialog
        {
            FileName = $"tres-sesion-{_selected.Track}-{_selected.StartedAt:yyyyMMdd-HHmm}.json",
            Filter = "JSON (*.json)|*.json"
        };
        if (dialog.ShowDialog() != true)
            return;
        File.WriteAllText(dialog.FileName, json, Encoding.UTF8);
        HistoryStatusLabel.Text = $"JSON exportado: {dialog.FileName}";
    }

    private async void OnReplayClicked(object sender, RoutedEventArgs e)
    {
        if (_selected is null || _client is null || _demoMode)
            return;
        StopReplay(clear: true);
        _replay = await _client.SessionReplayAsync(_selected.Id);
        if (_replay is null)
        {
            ReplayLabel.Text = $"Replay no disponible: {_client.UnavailableReason}";
            return;
        }
        var root = _replay.RootElement;
        _replayDuration = root.TryGetProperty("durationSeconds", out var d)
            && d.ValueKind == JsonValueKind.Number ? d.GetDouble() : 0;
        var samples = root.TryGetProperty("playerSamples", out var ps)
            && ps.ValueKind == JsonValueKind.Array ? ps.GetArrayLength() : 0;
        if (_replayDuration <= 0 || samples == 0)
        {
            ReplayLabel.Text = "Replay: esta sesión no tiene traza grabada que reproducir.";
            return;
        }
        ReplaySlider.Maximum = _replayDuration;
        ReplaySlider.Value = 0;
        ReplaySlider.IsEnabled = true;
        ReplayPlayButton.IsEnabled = true;
        ReplaySpeedButton.IsEnabled = true;
        _replayTime = 0;
        RenderReplayFrame();
        _replayTimer.Start();
        ReplayPlayButton.Content = "⏸";
    }

    private void OnReplayPlayPauseClicked(object sender, RoutedEventArgs e)
    {
        if (_replay is null)
            return;
        if (_replayTimer.IsEnabled)
        {
            _replayTimer.Stop();
            ReplayPlayButton.Content = "▶";
        }
        else
        {
            if (_replayTime >= _replayDuration)
                _replayTime = 0;
            _replayTimer.Start();
            ReplayPlayButton.Content = "⏸";
        }
    }

    private void OnReplaySpeedClicked(object sender, RoutedEventArgs e)
    {
        _replaySpeed = _replaySpeed >= 8 ? 0.5 : _replaySpeed * 2;
        ReplaySpeedButton.Content = $"{_replaySpeed:0.0}×";
    }

    private void OnReplaySeekChanged(object sender,
        RoutedPropertyChangedEventArgs<double> e)
    {
        if (_replay is null || _replaySeeking)
            return;
        _replayTime = e.NewValue;
        RenderReplayFrame();
    }

    private void AdvanceReplay()
    {
        _replayTime += 0.1 * _replaySpeed;
        if (_replayTime >= _replayDuration)
        {
            _replayTime = _replayDuration;
            _replayTimer.Stop();
            ReplayPlayButton.Content = "▶";
        }
        _replaySeeking = true;
        ReplaySlider.Value = _replayTime;
        _replaySeeking = false;
        RenderReplayFrame();
    }

    private void StopReplay(bool clear)
    {
        _replayTimer.Stop();
        ReplayPlayButton.Content = "▶";
        if (!clear)
            return;
        _replay?.Dispose();
        _replay = null;
        _replayTime = 0;
        _replayDuration = 0;
        ReplaySlider.Value = 0;
        ReplaySlider.IsEnabled = false;
        ReplayPlayButton.IsEnabled = false;
        ReplaySpeedButton.IsEnabled = false;
        ReplayLabel.Text = "Replay: elige una sesión y pulsa ▶ Replay.";
    }

    // Player sample fields (tres-session-replay v1): t, speedKmh, throttle,
    // brake, steering, gear, drs, gLat, gLon, gVert, worldX, worldZ,
    // lapProgress, sector, compound, tyreAgeLaps, fuelKg. Recorded data
    // only: replay never feeds the live pipeline nor the recorder.
    private void RenderReplayFrame()
    {
        if (_replay is null)
            return;
        var root = _replay.RootElement;
        JsonElement? frame = null;
        foreach (var sample in root.GetProperty("playerSamples").EnumerateArray())
        {
            if (sample[0].GetDouble() > _replayTime)
                break;
            frame = sample;
        }
        if (frame is not JsonElement f)
        {
            ReplayLabel.Text = $"Replay {_replayTime:0.0} / {_replayDuration:0.0} s · sin muestra aún";
            return;
        }
        string Num(int i, string fmt) => f.GetArrayLength() > i
            && f[i].ValueKind == JsonValueKind.Number
            ? f[i].GetDouble().ToString(fmt, CultureInfo.InvariantCulture) : "—";
        var rivals = 0;
        if (root.TryGetProperty("rivalSamples", out var rs))
            foreach (var sample in rs.EnumerateArray())
            {
                if (sample[0].GetDouble() > _replayTime)
                    break;
                rivals = sample.GetArrayLength() > 1
                    && sample[1].ValueKind == JsonValueKind.Array
                    ? sample[1].GetArrayLength() : 0;
            }
        if (f.GetArrayLength() > 12 && f[12].ValueKind == JsonValueKind.Number)
        {
            _cursorProgress = Math.Clamp(f[12].GetDouble(), 0, 1);
            DrawLapMap();
            DrawLapChart();
        }
        ReplayLabel.Text =
            $"Replay {_replayTime:0.0} / {_replayDuration:0.0} s · {Num(1, "0")} km/h · " +
            $"marcha {Num(5, "0")} · gas {Num(2, "0.00")} · freno {Num(3, "0.00")} · " +
            $"sector {Num(13, "0")} · progreso {Num(12, "0.000")} · {rivals} coches en traza";
    }

    /// <summary>Screenshot mode: example sessions, clearly demo data.</summary>
    public void LoadDemoData()
    {
        _demoMode = true;
        var now = DateTimeOffset.Now;
        _sessions = new[]
        {
            Demo(now, "Melbourne", "Carrera", 6, 81402, 9_400_000, favorite: true),
            Demo(now.AddHours(-2), "Melbourne", "Clasificación", 15, 80982, 2_100_000),
            Demo(now.AddDays(-1), "Zandvoort", "Carrera", 4, 72880, 8_700_000),
            Demo(now.AddDays(-2), "Spa", "Carrera", 9, 107315, 10_200_000),
            Demo(now.AddDays(-3), "Monza", "Carrera", 3, 82104, 7_900_000)
        };
        _selected = _sessions[0];
        _detail = JsonDocument.Parse(DemoDetailJson);
        RenderSessionList();
        HistoryStatusLabel.Text = "5 sesiones · 38,3 MB en disco · local (Node.js + SQLite)\n" +
                                  "Datos de ejemplo para captura; no son sesiones reales.";
        RenderDetail(_detail);
        BestSectorsLabel.Text = "Mejores sectores en Melbourne:  S1 27.214 · S2 25.891 · S3 27.877";
        CompareLabel.Text = "Anterior en Melbourne: P15 · mejor 1:20.982";
        _circuitBestLapMs = 80982;
        _previousBestLapMs = 80982;
        LoadDemoLapAnalysis();
    }

    private static HistorySessionSummary Demo(
        DateTimeOffset started, string track, string type, int position, int bestLapMs,
        long size, bool favorite = false) => new(
        Guid.NewGuid().ToString("N"), "f1", track, null, type, type, started,
        started.AddHours(1), 5400, true, true, favorite, position, bestLapMs,
        "HADJAR", 6, 57, size);

    private const string DemoDetailJson = """
        {
          "participants": [
            {"id":"f1-car:16","name":"LECLERC","raceNumber":16,"team":"Ferrari","teamColor":"#E80020","isPlayer":false},
            {"id":"f1-car:6","name":"HADJAR","raceNumber":6,"team":"RB","teamColor":"#6692FF","isPlayer":true}
          ],
          "laps": [
            {"participantId":"f1-car:6","lapNumber":1,"lapMs":84300,"sector1Ms":27900,"sector2Ms":26900,"sector3Ms":29500,"valid":true,"compound":"Blando"},
            {"participantId":"f1-car:6","lapNumber":10,"lapMs":82900,"sector1Ms":27500,"sector2Ms":26400,"sector3Ms":29000,"valid":true,"compound":"Blando"},
            {"participantId":"f1-car:6","lapNumber":20,"lapMs":83600,"sector1Ms":27800,"sector2Ms":26700,"sector3Ms":29100,"valid":true,"compound":"Blando"},
            {"participantId":"f1-car:6","lapNumber":23,"lapMs":84500,"sector1Ms":28100,"sector2Ms":26900,"sector3Ms":29500,"valid":true,"compound":"Medio"},
            {"participantId":"f1-car:6","lapNumber":35,"lapMs":82300,"sector1Ms":27300,"sector2Ms":26200,"sector3Ms":28800,"valid":true,"compound":"Medio"},
            {"participantId":"f1-car:6","lapNumber":48,"lapMs":81402,"sector1Ms":27214,"sector2Ms":25891,"sector3Ms":27877,"valid":true,"compound":"Medio"},
            {"participantId":"f1-car:6","lapNumber":57,"lapMs":82100,"sector1Ms":27400,"sector2Ms":26100,"sector3Ms":28600,"valid":true,"compound":"Medio"}
          ],
          "events": [
            {"seq":0,"code":"LGOT","label":"Salida","detail":null,"sessionTime":12,"vehicleIndex":null,"lapNumber":1},
            {"seq":1,"code":"SCAR","label":"Safety car","detail":"desplegado","sessionTime":1500,"vehicleIndex":null,"lapNumber":14},
            {"seq":2,"code":"PENA","label":"Penalización","detail":"HADJAR · +5 s · vuelta 31","sessionTime":2900,"vehicleIndex":6,"lapNumber":31},
            {"seq":3,"code":"FTLP","label":"Vuelta rápida","detail":"HADJAR · 81.402 s","sessionTime":4300,"vehicleIndex":6,"lapNumber":48}
          ],
          "setupChanges": [
            {"seq":0,"at":null,"field":"Alerón delantero","before":"31","after":"32","verdict":"Mejora (-0.084 s en su mejor sector)"},
            {"seq":1,"at":null,"field":"Presiones delanteras (psi)","before":"23.50/23.50","after":"23.00/23.00","verdict":"Sin mejora (+0.041 s en su mejor sector)"}
          ],
          "notes": [{"seq":0,"at":null,"kind":"engineer","text":"Pierdes en el S2: prueba +1 de alerón delantero y compara."}],
          "finalClassification": [
            {"position":1,"vehicleIndex":16,"participantId":"f1-car:16","name":"LECLERC","raceNumber":16,"team":"Ferrari","teamColor":"#E80020","isPlayer":false,"numLaps":57,"gridPosition":1,"points":25,"pitStops":1,"resultStatus":3,"resultLabel":"Finalizado","bestLapMs":81402,"totalRaceTime":5400.0,"penaltiesTime":0,"numPenalties":0,"tyreStints":null},
            {"position":2,"vehicleIndex":1,"participantId":"f1-car:1","name":"VERSTAPPEN","raceNumber":1,"team":"Red Bull","teamColor":"#3671C6","isPlayer":false,"numLaps":57,"gridPosition":2,"points":18,"pitStops":1,"resultStatus":3,"resultLabel":"Finalizado","bestLapMs":81589,"totalRaceTime":5402.314,"penaltiesTime":0,"numPenalties":0,"tyreStints":null},
            {"position":6,"vehicleIndex":6,"participantId":"f1-car:6","name":"HADJAR","raceNumber":6,"team":"RB","teamColor":"#6692FF","isPlayer":true,"numLaps":57,"gridPosition":9,"points":8,"pitStops":1,"resultStatus":3,"resultLabel":"Finalizado","bestLapMs":81402,"totalRaceTime":5414.562,"penaltiesTime":5,"numPenalties":1,"tyreStints":null}
          ],
          "meta": {"playerSetup": {"frontWing":32,"rearWing":28,"diffOn":55,"diffOff":45,"frontHeight":22,"rearHeight":38,"brakePressure":98,"brakeBias":56}},
          "chunkStats": []
        }
        """;

    private static TextBlock Muted(string text) => new()
    {
        Text = text, Foreground = MutedBrush, FontSize = 11, TextWrapping = TextWrapping.Wrap
    };

    private static StackPanel StatRow(string label, string value, Brush valueBrush)
    {
        var panel = new StackPanel { Margin = new Thickness(0, 0, 0, 8) };
        panel.Children.Add(new TextBlock { Text = label, Foreground = MutedBrush, FontSize = 11 });
        panel.Children.Add(new TextBlock
        {
            Text = value, Foreground = valueBrush, FontSize = 16, FontWeight = FontWeights.Bold
        });
        return panel;
    }

    private static Border Row(string[] cells, Brush brush, bool bold, bool header = false,
        bool highlight = false, string? teamColor = null)
    {
        var grid = new Grid();
        var widths = new[] { 44.0, 0, 86, 76, 104 };
        for (var i = 0; i < cells.Length; i++)
            grid.ColumnDefinitions.Add(new ColumnDefinition
            {
                Width = widths[i] == 0
                    ? new GridLength(1, GridUnitType.Star)
                    : new GridLength(widths[i])
            });
        for (var i = 0; i < cells.Length; i++)
        {
            var text = new TextBlock
            {
                Text = cells[i],
                Foreground = header ? MutedBrush : brush,
                FontSize = header ? 11 : 13,
                FontWeight = bold || header ? FontWeights.Bold : FontWeights.Normal,
                TextAlignment = i >= 2 ? TextAlignment.Right : TextAlignment.Left,
                TextTrimming = TextTrimming.CharacterEllipsis
            };
            if (i == 1 && teamColor is not null)
            {
                var stack = new StackPanel { Orientation = Orientation.Horizontal };
                stack.Children.Add(new Border
                {
                    Width = 4, Margin = new Thickness(0, 1, 8, 1),
                    Background = ParseBrush(teamColor)
                });
                stack.Children.Add(text);
                Grid.SetColumn(stack, i);
                grid.Children.Add(stack);
            }
            else
            {
                Grid.SetColumn(text, i);
                grid.Children.Add(text);
            }
        }

        return new Border
        {
            Background = highlight ? SelectedBrush : Brushes.Transparent,
            BorderBrush = highlight ? CyanBrush : Brushes.Transparent,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(5),
            Padding = new Thickness(8, 5, 8, 5),
            Margin = new Thickness(0, 0, 0, 2),
            Child = grid
        };
    }

    private static Brush ParseBrush(string? hex)
    {
        try
        {
            return hex is not null && ColorConverter.ConvertFromString(hex) is Color color
                ? new SolidColorBrush(color)
                : MutedBrush;
        }
        catch
        {
            return MutedBrush;
        }
    }

    private static string Code(string name)
    {
        var letters = new string(name.Where(char.IsLetter).ToArray()).ToUpperInvariant();
        return letters.Length >= 3 ? letters[..3] : letters;
    }

    private static string FormatLapMs(int? lapMs)
    {
        if (lapMs is not int value || value <= 0)
            return "—";
        var time = TimeSpan.FromMilliseconds(value);
        return time.TotalMinutes >= 1
            ? $"{(int)time.TotalMinutes}:{time.Seconds:00}.{time.Milliseconds:000}"
            : $"{time.Seconds}.{time.Milliseconds:000}";
    }

    private static string FormatSectorMs(int? sectorMs) =>
        sectorMs is int value && value > 0
            ? $"{value / 1000}.{value % 1000:000}"
            : "—";

    private static string FormatBytes(long bytes) => bytes switch
    {
        >= 1024 * 1024 => $"{bytes / 1024.0 / 1024.0:0.0} MB".Replace('.', ','),
        >= 1024 => $"{bytes / 1024.0:0} KB",
        _ => $"{bytes} B"
    };

    private static string FormatClock(double seconds)
    {
        var time = TimeSpan.FromSeconds(seconds);
        return time.TotalHours >= 1
            ? $"{(int)time.TotalHours}:{time.Minutes:00}:{time.Seconds:00}"
            : $"{time.Minutes:00}:{time.Seconds:00}";
    }

    private static string Int(JsonElement element, string name) =>
        element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.Number
            ? value.GetRawText() : "—";
}
