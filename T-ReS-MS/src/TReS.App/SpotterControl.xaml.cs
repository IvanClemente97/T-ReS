using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using TReS.Domain;
using TReS.Telemetry;

namespace TReS.App;

/// <summary>Separate SPOTTER space: dynamic engineer voice/text, own
/// switches, event-only speech with cooldown (no spam, never retained).</summary>
public partial class SpotterControl : UserControl
{
    private static readonly Brush TextBrush = Frozen(230, 240, 250);
    private static readonly Brush MutedBrush = Frozen(157, 180, 204);
    private static readonly Brush AmberBrush = Frozen(245, 181, 68);
    private static readonly Brush RedBrush = Frozen(248, 113, 113);
    private readonly EngineerVoiceService _voice = new(rate: 0, volume: 100);
    private readonly Dictionary<string, DateTimeOffset> _lastSpoken = new();
    private DateTimeOffset _lastAnySpeech = DateTimeOffset.MinValue;
    private DateTimeOffset _lastObserveUtc = DateTimeOffset.MinValue;
    private readonly SpotterProximityTracker _proximity = new();
    private readonly SpotterTrendTracker _trends = new();

    public SpotterControl()
    {
        InitializeComponent();
        SpotterToggle.Checked += (_, _) => SpotterStatus.Text = "Spotter activo.";
        SpotterToggle.Unchecked += (_, _) =>
        {
            AdvicePanel.Children.Clear();
            SpotterStatus.Text = "Spotter apagado.";
        };
    }

    private static Brush Frozen(byte r, byte g, byte b)
    {
        var brush = new SolidColorBrush(Color.FromRgb(r, g, b));
        brush.Freeze();
        return brush;
    }

    public void Observe(SessionSnapshot? snapshot, bool retained, DateTimeOffset now, bool uiVisible = true)
    {
        if (SpotterToggle.IsChecked != true)
            return;
        // Observe runs every render frame; rebuilding the advice panel at
        // 60 Hz starved the map. 4 Hz is plenty for text and voice events.
        if (now - _lastObserveUtc < TimeSpan.FromMilliseconds(250))
            return;
        _lastObserveUtc = now;
        var advice = SpotterAdvisor.Advise(retained ? null : snapshot)
            .Concat(_proximity.Observe(retained ? null : snapshot))
            .Concat(_trends.Observe(retained ? null : snapshot))
            .OrderByDescending(item => item.Priority)
            .ToList();
        if (!uiVisible)
        {
            // Voice still works from TIMING; only the hidden panel
            // rebuild is skipped.
            SpeakAdvice(advice, retained, now);
            return;
        }
        AdvicePanel.Children.Clear();
        foreach (var item in advice)
            AdvicePanel.Children.Add(new TextBlock
            {
                Text = (item.Priority >= 3 ? "🔴 " : item.Priority == 2 ? "🟠 " : "• ") + item.Text,
                Foreground = item.Priority >= 3 ? RedBrush
                    : item.Priority == 2 ? AmberBrush : TextBrush,
                FontSize = 15, Margin = new Thickness(0, 0, 0, 8), TextWrapping = TextWrapping.Wrap
            });
        SpotterStatus.Text = retained
            ? "Datos retenidos: el spotter no habla sobre telemetría pausada."
            : "Datos reales del snapshot; «—» cuando el simulador no da el dato.";
        SpeakAdvice(advice, retained, now);
    }

    private void SpeakAdvice(
        System.Collections.Generic.IReadOnlyList<SpotterAdvice> advice,
        bool retained, DateTimeOffset now)
    {
        if (retained || SpotterVoiceToggle.IsChecked != true)
            return;
        foreach (var item in advice)
        {
            if (item.Priority < 2)
                continue;
            // Side-by-side is urgent: it may speak 3 s after the last
            // phrase; everything else keeps the 8 s anti-spam gap.
            var anyGap = item.Priority >= 3
                ? TimeSpan.FromSeconds(3)
                : TimeSpan.FromSeconds(8);
            if (now - _lastAnySpeech < anyGap)
                continue;
            var kindCooldown = item.Kind.StartsWith("paralelo-", StringComparison.Ordinal) ||
                               item.Kind.StartsWith("libre-", StringComparison.Ordinal) ||
                               item.Kind.StartsWith("pegado-", StringComparison.Ordinal)
                ? TimeSpan.FromSeconds(6)
                : item.Kind.StartsWith("tendencia-", StringComparison.Ordinal)
                    ? TimeSpan.FromSeconds(25)
                    : item.Kind is "sector-zona" or "combustible-tendencia" or "desgaste" or "ritmo"
                        ? TimeSpan.FromSeconds(45)
                        : TimeSpan.FromSeconds(30);
            if (_lastSpoken.TryGetValue(item.Kind, out var last) &&
                now - last < kindCooldown)
                continue;
            _voice.Speak(item.Text);
            _lastSpoken[item.Kind] = now;
            _lastAnySpeech = now;
            break; // one event at a time
        }
    }
}
