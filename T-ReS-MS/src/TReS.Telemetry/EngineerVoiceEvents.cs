using System;
using System.Collections.Generic;
using TReS.Domain;

namespace TReS.Telemetry;

/// <summary>What the voice engine needs to decide whether to speak.</summary>
public sealed record EngineerVoiceInput(
    bool EngineerEnabled,
    bool VoiceEnabled,
    bool Retained,
    EngineerLayout Layout,
    string? SessionDetail,
    int? PlayerPosition,
    int? CompletedLaps,
    TimeSpan? PlayerBestLap,
    string? RecommendationKey,
    string? RecommendationVoiceText,
    double? GapAheadSeconds,
    double? GapBehindSeconds);

/// <summary>
/// Decides when the engineer speaks. Pure logic, no audio: the app feeds it
/// snapshots and speaks whatever phrases come back. Rules: only relevant
/// events (layout/session change, new recommendation, completed lap in
/// qualifying with position and best lap, critical gaps in race), each
/// category with its own cooldown, never on retained data, and the same
/// recommendation is not repeated for a minute. The queue cannot accumulate
/// because at most one phrase is emitted per observation.
/// </summary>
public sealed class EngineerVoiceEvents
{
    public static readonly TimeSpan RecommendationCooldown = TimeSpan.FromSeconds(60);
    public static readonly TimeSpan GapCooldown = TimeSpan.FromSeconds(45);
    public static readonly TimeSpan LayoutCooldown = TimeSpan.FromSeconds(10);

    private EngineerLayout? _lastLayout;
    private string? _lastSessionDetail;
    private int? _lastCompletedLaps;
    private TimeSpan? _lastBestLap;
    private string? _lastRecommendationKey;
    private DateTimeOffset _lastRecommendationAt = DateTimeOffset.MinValue;
    private DateTimeOffset _lastGapAt = DateTimeOffset.MinValue;
    private DateTimeOffset _lastLayoutAt = DateTimeOffset.MinValue;
    private bool _wasEnabled;

    public void Reset()
    {
        _lastLayout = null;
        _lastSessionDetail = null;
        _lastCompletedLaps = null;
        _lastBestLap = null;
        _lastRecommendationKey = null;
        _lastRecommendationAt = DateTimeOffset.MinValue;
        _lastGapAt = DateTimeOffset.MinValue;
        _lastLayoutAt = DateTimeOffset.MinValue;
        _wasEnabled = false;
    }

    /// <summary>Returns at most one phrase to speak, or null to stay quiet.</summary>
    public string? Observe(EngineerVoiceInput input, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(input);
        if (!input.EngineerEnabled || !input.VoiceEnabled)
        {
            _wasEnabled = false;
            return null;
        }

        if (!_wasEnabled)
        {
            // Just switched on: sync state silently so enabling voice does
            // not replay old events. The app itself announces activation.
            _wasEnabled = true;
            Sync(input, syncRecommendation: true);
            return null;
        }

        if (input.Retained)
        {
            // Reviewing frozen data: stay quiet, but keep state synced so
            // resuming live does not burst stale events.
            Sync(input, syncRecommendation: true);
            return null;
        }

        // Session/layout change is the most important announcement.
        if (_lastLayout is not null &&
            (input.Layout != _lastLayout || input.SessionDetail != _lastSessionDetail) &&
            now - _lastLayoutAt >= LayoutCooldown)
        {
            _lastLayoutAt = now;
            Sync(input);
            return input.Layout switch
            {
                EngineerLayout.Qualifying =>
                    $"Modo ingeniero: clasificación{(input.SessionDetail is null ? string.Empty : $" {input.SessionDetail}")}. Torre de sectores activa.",
                EngineerLayout.Race => "Modo ingeniero: carrera. Gaps y estrategia activos.",
                EngineerLayout.Practice => "Modo ingeniero: práctica. Tandas y setup activos.",
                _ => "Modo ingeniero activo."
            };
        }

        // Qualifying/practice: a completed lap that improves the best lap.
        var lapCompleted = input.CompletedLaps is int laps &&
                           _lastCompletedLaps is int previousLaps && laps > previousLaps;
        var bestImproved = input.PlayerBestLap is TimeSpan best &&
                           (_lastBestLap is null || best < _lastBestLap.Value);
        if (lapCompleted && bestImproved &&
            input.Layout is EngineerLayout.Qualifying or EngineerLayout.Practice)
        {
            var position = input.PlayerPosition is int pos ? $"P{pos}. " : string.Empty;
            Sync(input);
            return $"{position}Mejor vuelta {FormatLapForVoice(input.PlayerBestLap!.Value)}.";
        }

        // New recommendation (key changed) outside cooldown.
        if (input.RecommendationKey is not null &&
            input.RecommendationKey != "sin-datos" &&
            input.RecommendationKey != _lastRecommendationKey &&
            now - _lastRecommendationAt >= RecommendationCooldown &&
            !string.IsNullOrWhiteSpace(input.RecommendationVoiceText))
        {
            _lastRecommendationAt = now;
            Sync(input, syncRecommendation: true);
            return input.RecommendationVoiceText;
        }

        // Race: critical gaps, throttled.
        if (input.Layout == EngineerLayout.Race && now - _lastGapAt >= GapCooldown)
        {
            if (input.GapBehindSeconds is double behind && behind > 0 && behind < 0.8)
            {
                _lastGapAt = now;
                Sync(input);
                return "El de detrás está a menos de ocho décimas. Defiende.";
            }

            if (input.GapAheadSeconds is double ahead && ahead > 0 && ahead < 0.8)
            {
                _lastGapAt = now;
                Sync(input);
                return "Estás a menos de ocho décimas del de delante. A por él.";
            }
        }

        Sync(input);
        return null;
    }

    private void Sync(EngineerVoiceInput input, bool syncRecommendation = false)
    {
        _lastLayout = input.Layout;
        _lastSessionDetail = input.SessionDetail;
        _lastCompletedLaps = input.CompletedLaps;
        _lastBestLap = input.PlayerBestLap;
        // The recommendation key is only synced when spoken (or on
        // activation/retained): syncing it every observation would swallow
        // a recommendation that appears during cooldown.
        if (syncRecommendation && input.RecommendationKey is not null)
            _lastRecommendationKey = input.RecommendationKey;
    }

    public static string FormatLapForVoice(TimeSpan lap)
    {
        var minutes = (int)lap.TotalMinutes;
        var seconds = lap.TotalSeconds - minutes * 60;
        var secondsText = seconds.ToString("0.0", System.Globalization.CultureInfo.InvariantCulture)
            .Replace('.', ',');
        return minutes > 0
            ? $"{minutes} minuto{(minutes == 1 ? string.Empty : "s")} {secondsText}"
            : $"{secondsText} segundos";
    }
}
