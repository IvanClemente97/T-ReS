using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Globalization;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Shapes;
using TReS.Domain;
using TReS.Telemetry;
using TReS.TrackData;

namespace TReS.App;

/// <summary>
/// Engineer mode UI: when INGENIERO is on, the TIMING tab is replaced by
/// the engineer layout for the current session (qualifying tower with
/// sectors, race gaps/strategy, practice stints), automatically and
/// without changing tab. Setup lives in its own SETUP tab (setup sheet,
/// recommendations, alternatives, symptoms, last change, saved-setup
/// library, actual→recommended, sectors, tyres, voice); TIMING only
/// shows race/lap notices plus a short pointer to SETUP. The SETUP tab
/// works with the engineer off: the sheet is real telemetry, only the
/// recommendations need INGENIERO on. Text refreshes at most at 4 Hz; the 60 Hz map in
/// the normal view is untouched. Recommendations are advisory only: Ivan
/// applies adjustments in the garage. Voice is local Windows TTS, off by
/// default, event-driven with anti-spam cooldowns.
/// </summary>
public partial class MainWindow
{
    private static readonly TimeSpan EngineerRefreshInterval = TimeSpan.FromMilliseconds(250);
    private static readonly Brush PurpleBrush = FrozenBrush(192, 132, 252);
    private static readonly Brush GreenBrush = FrozenBrush(74, 222, 128);
    private static readonly Brush YellowBrush = FrozenBrush(245, 197, 66);
    private static readonly Brush RedBrush = FrozenBrush(248, 113, 113);

    private readonly SetupChangeTracker _setupChanges = new();
    private readonly PlayerTraceRecorder _traceRecorder = new();
    private DriverSymptom _driverSymptom = DriverSymptom.None;
    private string? _symptomSessionKey;
    private readonly EngineerVoiceEvents _voiceEvents = new();
    private EngineerVoiceService? _voiceService;
    private bool _engineerEnabled;
    private bool _initializingEngineer;
    private bool _engineerVoiceEnabled;
    private string _currentTab = "timing";
    private DateTimeOffset _lastEngineerRefreshUtc = DateTimeOffset.MinValue;

    private void InitializeEngineer()
    {
        // The engineer tower is the shared TowerControl; its rows are
        // filled by UpdateTower together with TIMING/TELEMETRÍA/ESTRATEGIA.
        _engineerEnabled = _settings.EngineerEnabled;
        _engineerVoiceEnabled = _settings.EngineerVoiceEnabled;
        // Setting IsChecked fires Checked/Unchecked; suppress the handlers
        // while initialising so startup never speaks or persists.
        _initializingEngineer = true;
        EngineerToggle.IsChecked = _engineerEnabled;
        EngineerVoiceToggle.IsChecked = _engineerVoiceEnabled;
        _initializingEngineer = false;
        UpdateEngineerVisibility();
        UpdateVoiceStatusLabel();
    }

    private void OnEngineerToggled(object sender, RoutedEventArgs e)
    {
        if (_initializingEngineer)
            return;
        _engineerEnabled = EngineerToggle.IsChecked == true;
        PersistEngineerPreferences();
        UpdateEngineerVisibility();
        if (_engineerEnabled && _engineerVoiceEnabled)
            SpeakEngineer("Ingeniero activado.");
        if (!_engineerEnabled)
            _voiceService?.Stop();
        _lastEngineerRefreshUtc = DateTimeOffset.MinValue;
        if (!_isClosing)
            RefreshDashboard();
    }

    private void OnEngineerVoiceToggled(object sender, RoutedEventArgs e)
    {
        if (_initializingEngineer)
            return;
        _engineerVoiceEnabled = EngineerVoiceToggle.IsChecked == true;
        PersistEngineerPreferences();
        _voiceEvents.Reset();
        UpdateVoiceStatusLabel();
        if (_engineerVoiceEnabled)
            SpeakEngineer("Voz del ingeniero activada. Te avisaré solo de lo importante.");
        else
            _voiceService?.Stop();
    }

    private void OnEngineerVoiceTestClicked(object sender, RoutedEventArgs e)
    {
        // Test speaks even if the voice toggle is off, so Ivan can check
        // the installed voice before enabling announcements.
        EnsureVoiceService();
        if (_voiceService is { IsAvailable: true })
        {
            _voiceService.Speak(
                "Radio check. Soy tu ingeniero. Si me oyes en español, la voz está lista.");
        }

        UpdateVoiceStatusLabel();
    }

    private void OnEngineerSymptomClicked(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: string tag } &&
            Enum.TryParse<DriverSymptom>(tag, out var symptom))
        {
            _driverSymptom = symptom;
            QueueEngineerNote($"Síntoma marcado por el piloto: {symptom}");
            UpdateSymptomButtons();
            _lastEngineerRefreshUtc = DateTimeOffset.MinValue;
            if (!_isClosing)
                RefreshDashboard();
        }
    }

    private void UpdateSymptomButtons()
    {
        void Mark(Button button, DriverSymptom symptom, string label) =>
            button.Content = _driverSymptom == symptom ? $"✓ {label}" : label;
        Mark(SymptomUndersteerButton, DriverSymptom.Understeer, "Subvira");
        Mark(SymptomOversteerButton, DriverSymptom.Oversteer, "Sobrevira");
        Mark(SymptomWheelspinButton, DriverSymptom.Wheelspin, "Patina al salir");
        Mark(SymptomBrakeLockingButton, DriverSymptom.BrakeLocking, "Bloqueo al frenar");
        Mark(SymptomNoneButton, DriverSymptom.None, "Sin síntoma");
    }

    private void PersistEngineerPreferences()
    {
        if (_screenshotPath is not null)
            return; // Screenshot mode never persists anything.
        var error = TelemetryAppSettings.SaveEngineerPreferences(
            _engineerEnabled, _engineerVoiceEnabled,
            _settings.EngineerVoiceRate, _settings.EngineerVoiceVolume);
        if (error is not null)
            EngineerVoiceStatusLabel.Text = $"No se pudo guardar la preferencia: {error}";
    }

    private void EnsureVoiceService()
    {
        _voiceService ??= new EngineerVoiceService(
            _settings.EngineerVoiceRate, _settings.EngineerVoiceVolume);
    }

    private void SpeakEngineer(string text)
    {
        EnsureVoiceService();
        _voiceService?.Speak(text);
        UpdateVoiceStatusLabel();
    }

    private void UpdateVoiceStatusLabel()
    {
        if (!_engineerVoiceEnabled && _voiceService is null)
        {
            EngineerVoiceStatusLabel.Text =
                "Voz desactivada. Activa VOZ en la barra superior o pulsa «Probar voz».";
            return;
        }

        EnsureVoiceService();
        if (_voiceService is not { IsAvailable: true })
        {
            EngineerVoiceStatusLabel.Text =
                $"Voz no disponible: {_voiceService?.Error ?? "SAPI no responde"}. " +
                "El ingeniero sigue funcionando en pantalla.";
            return;
        }

        EngineerVoiceStatusLabel.Text = _voiceService.HasSpanishVoice
            ? $"Voz en español: {_voiceService.SelectedVoiceName}. Solo eventos relevantes, con pausas anti-spam."
            : $"Sin voz en español instalada: se usa la predeterminada ({_voiceService.SelectedVoiceName}). " +
              "Instala una voz es-ES en Configuración de Windows > Hora e idioma > Voz para oírlo en español.";
        EngineerSettingsLabel.Text =
            "Activa INGENIERO en la barra superior: la pestaña TIMING se adapta sola a " +
            "clasificación, carrera o práctica sin cambiar de pestaña. El ingeniero " +
            "recomienda ajustes y tú los aplicas en boxes (la telemetría es solo lectura). " +
            EngineerVoiceStatusLabel.Text;
    }

    /// <summary>
    /// Engineer replaces TIMING only; other tabs keep their views. SETUP
    /// is owned by SetTab and is never hidden here: it must stay visible
    /// with the engineer on or off.
    /// </summary>
    private void UpdateEngineerVisibility()
    {
        var showEngineer = _engineerEnabled && _currentTab == "timing";
        EngineerPanel.Visibility = showEngineer ? Visibility.Visible : Visibility.Collapsed;
        if (_currentTab == "timing")
            MainPanelsGrid.Visibility = showEngineer ? Visibility.Collapsed : Visibility.Visible;
        SetupPanel.Visibility = _currentTab == "setup" ? Visibility.Visible : Visibility.Collapsed;
        // Toggling the engineer swaps the TIMING layout: force the main
        // map to repaint at its new size even with retained data, whose
        // frozen timestamp would otherwise look "unchanged".
        _forceStaticRebuild = true;
        _fastMapIdentityKey = null;
        _lastRenderedSnapshotKey = null;
    }

    private void UpdateEngineer(SessionSnapshot? snapshot, bool retained, DateTimeOffset now)
    {
        // Trace recording runs even with the engineer off (decimated inside
        // to ~20 Hz), so the circuit profile is ready the moment Ivan
        // enables it. Retained data is frozen and must not be re-recorded.
        if (snapshot is not null && !retained)
            _traceRecorder.Observe(snapshot, now);
        // Setup library: save/comment per game+circuit even on other tabs.
        if (snapshot is not null)
            ObserveSetupLibrary(
                snapshot,
                snapshot.Cars.FirstOrDefault(car => car.IsPlayer),
                retained);
        // The SETUP tab must work with the engineer off (setup sheet,
        // sectors, tyres); recommendations still need INGENIERO on.
        // Engineer/SETUP screens only repaint when visible; trace and
        // setup-library data above keep recording on every tab.
        if (_currentTab is not ("timing" or "setup"))
            return;
        if (!_engineerEnabled && _currentTab != "setup")
            return;
        if (now - _lastEngineerRefreshUtc < EngineerRefreshInterval && snapshot is not null)
            return;
        _lastEngineerRefreshUtc = now;

        if (snapshot is null)
        {
            EngineerCenterTitle.Text = "▥  INGENIERO · ESPERANDO TELEMETRÍA";
            SessionStatusLabel.Text = string.Empty;
            EngineerDetailLabel.Text =
                $"Esperando telemetría…\n{ListeningText()}\n" +
                "En cuanto haya sesión, el diseño se pondrá solo según sea práctica, clasificación o carrera.";
            EngineerProfileLabel.Text =
                "Perfil del circuito: aprendiendo… da una vuelta completa y el ingeniero conocerá el circuito.";
            EngineerAdviceLabel.Text = _engineerEnabled
                ? "Sin recomendación: faltan vueltas de referencia."
                : "Ingeniero desactivado: activa INGENIERO en la barra superior para ver recomendaciones. La hoja de setup funciona sin él.";
            EngineerTimingAdviceLabel.Text = "Sin avisos de carrera por ahora.";
            SetupDiffLabel.Text = "Sin recomendación de ajuste por ahora.";
            SetupSectorLabel.Text = "S1 — · S2 — · S3 —\nVuelta teórica —";
            SetupTyresLabel.Text = "Sin datos de neumático todavía.";
            UpdateSetupSheet(null, null, null);
            return;
        }

        if (!_engineerEnabled)
        {
            // SETUP with the engineer off: real sheet/sectors/tyres and
            // last-change tracking, no advisor and no voice.
            var offSignals = _traceRecorder.Signals();
            _setupChanges.Observe(snapshot, now, offSignals);
            var offPlayer = snapshot.Cars.FirstOrDefault(car => car.IsPlayer);
            EngineerSetupPlayerLabel.Text = offPlayer is null
                ? string.Empty
                : $"● {DriverCode(offPlayer.Driver.DisplayName)} · Nº{offPlayer.RaceNumber?.ToString(CultureInfo.InvariantCulture) ?? "—"}";
            UpdateSetupSheet(snapshot.PlayerSetup, offPlayer, null);
            EngineerProfileLabel.Text =
                "Perfil del circuito: activa INGENIERO en la barra superior para que el ingeniero lo infiera de tu trazada.";
            EngineerAdviceLabel.Text =
                "Ingeniero desactivado: activa INGENIERO en la barra superior para ver la recomendación principal, las alternativas y los síntomas. La hoja de setup de la izquierda es telemetría real y funciona sin él.";
            SetupDiffLabel.Text = "— (activa INGENIERO para ver actual → recomendado)";
            UpdateSetupSideLabels(offPlayer, null);
            EngineerLastChangeLabel.Text = _setupChanges.LastChanges.Count == 0
                ? "Último cambio: — (aún no se ha detectado ningún cambio de setup en esta sesión)"
                : $"Último cambio: {string.Join(", ", _setupChanges.LastChanges)}";
            var offHistory = EngineerAdvisor.HistoryVerdicts(snapshot, _setupChanges, offSignals);
            EngineerChangeHistoryLabel.Text = offHistory.Count == 0
                ? string.Empty
                : "Historial de cambios:\n" + string.Join("\n", offHistory.Select(v => $"· {v}"));
            return;
        }

        var signals = _traceRecorder.Signals();
        var profile = EngineerSignalAnalyzer.ClassifyProfile(signals);
        _setupChanges.Observe(snapshot, now, signals);
        var sessionKey = $"{snapshot.SimulatorId}|{snapshot.SessionId}|{snapshot.Phase}";
        if (_symptomSessionKey is not null && sessionKey != _symptomSessionKey &&
            _driverSymptom != DriverSymptom.None)
        {
            _driverSymptom = DriverSymptom.None;
            UpdateSymptomButtons();
        }

        if (_sectorHistorySessionKey is not null && sessionKey != _sectorHistorySessionKey)
        {
            foreach (var history in _sectorBestHistory)
                history.Clear();
        }

        _sectorHistorySessionKey = sessionKey;
        _symptomSessionKey = sessionKey;
        var layout = EngineerLayoutSelector.Select(snapshot.Phase);
        var report = EngineerSectorAnalyzer.Analyze(snapshot);
        var allRecommendations = EngineerAdvisor.Advise(
            snapshot, report, _setupChanges, signals, profile, _driverSymptom);
        _lastEngineerSnapshot = snapshot;
        _lastEngineerSignals = signals;
        // Descartar hides that exact recommendation until the situation
        // (and therefore its key) changes; alternatives move up.
        var recommendations = allRecommendations
            .Where(r => r.Key != _dismissedRecommendationKey)
            .ToArray();
        if (recommendations.Length == 0)
            recommendations = allRecommendations.Take(1).ToArray();
        var previousPrincipalKey = _currentPrincipalKey;
        _currentPrincipalKey = recommendations
            .FirstOrDefault(r => r.IsSetupChange && !r.IsAlternative)?.Key
            ?? recommendations.FirstOrDefault()?.Key;
        if (_currentPrincipalKey is not null && _currentPrincipalKey != previousPrincipalKey &&
            recommendations.FirstOrDefault() is { } principal)
        {
            QueueEngineerNote(
                $"Recomendación del ingeniero: {principal.Title} — {principal.Detail}");
        }
        SessionStatusLabel.Text =
            $"● Sesión: {snapshot.SessionDetail ?? FormatPhase(snapshot.Phase)}" +
            (snapshot.FlagLabel is not null ? $" · {snapshot.FlagLabel}" : string.Empty) +
            (snapshot.WeatherLabel is not null
                ? $"\n{snapshot.WeatherLabel} · Pista {snapshot.TrackTemperatureC?.ToString(CultureInfo.InvariantCulture) ?? "—"}°C · Aire {snapshot.AirTemperatureC?.ToString(CultureInfo.InvariantCulture) ?? "—"}°C"
                : string.Empty);
        var player = snapshot.Cars.FirstOrDefault(car => car.IsPlayer);
        EngineerProfileLabel.Text =
            $"Perfil del circuito: {profile.Label} — {profile.Justification}." +
            (signals.HasEnoughData
                ? $" Señales: punta {FormatSignal(signals.TopSpeedKmh, "0")} km/h · " +
                  $"a fondo {FormatSignal(signals.FullThrottlePercent, "0")}% · " +
                  $"frenando {FormatSignal(signals.BrakingPercent, "0")}%."
                : string.Empty);

        UpdateEngineerCenter(snapshot, report, layout, player);
        var principalParameter = recommendations
            .FirstOrDefault(recommendation => recommendation.IsSetupChange &&
                                             !recommendation.IsAlternative)?.Parameter;
        UpdateSetupSheet(snapshot.PlayerSetup, player, principalParameter);
        EngineerLastChangeLabel.Text = _setupChanges.LastChanges.Count == 0
            ? "Último cambio: — (aún no se ha detectado ningún cambio de setup en esta sesión)"
            : $"Último cambio: {string.Join(", ", _setupChanges.LastChanges)}";
        var historyVerdicts = EngineerAdvisor.HistoryVerdicts(snapshot, _setupChanges, signals);
        EngineerChangeHistoryLabel.Text = historyVerdicts.Count == 0
            ? string.Empty
            : "Historial de cambios:\n" + string.Join("\n", historyVerdicts.Select(v => $"· {v}"));
        var alternativeNumber = 0;
        EngineerAdviceLabel.Text =
            (_acknowledgedRecommendationKey is not null &&
             _acknowledgedRecommendationKey == _currentPrincipalKey
                ? "✓ Registrado. Aplica el ajuste en boxes y compara; te diré si ha funcionado.\n\n"
                : string.Empty) +
            string.Join("\n\n", recommendations.Select(recommendation =>
        {
            var prefix = recommendation.IsSetupChange
                ? recommendation.IsAlternative
                    ? $"Alternativa {++alternativeNumber}: "
                    : "Principal: "
                : string.Empty;
            return $"{prefix}{recommendation.Title} (confianza {recommendation.Confidence}): {recommendation.Detail}";
        }));

        // TIMING engineer box: race/lap notices only, never setup detail
        // or symptom buttons. A pending setup recommendation is just a
        // short pointer to the SETUP tab.
        var raceNotices = recommendations
            .Where(recommendation => !recommendation.IsSetupChange)
            .Select(recommendation => $"{recommendation.Title}: {recommendation.Detail}")
            .ToList();
        if (recommendations.Any(recommendation => recommendation.IsSetupChange))
            raceNotices.Add("⚙ Nueva recomendación de ajuste en SETUP.");
        EngineerTimingAdviceLabel.Text = raceNotices.Count == 0
            ? "Sin avisos de carrera por ahora."
            : string.Join("\n\n", raceNotices);

        // SETUP right column: actual → recomendado (principal first,
        // then alternatives), sectors/theoretical and tyres.
        var setupRecommendations = recommendations
            .Where(recommendation => recommendation.IsSetupChange)
            .ToArray();
        var alternativeDiffNumber = 0;
        SetupDiffLabel.Text = layout == EngineerLayout.Race
            ? "En carrera el ingeniero no recomienda mejoras de setup: " +
              "solo gaps, combustible, neumáticos y tráfico. Las mejoras " +
              "de setup se dan en práctica y clasificación."
            : setupRecommendations.Length == 0
            ? "Sin cambios recomendados: se mantiene el setup actual."
            : string.Join("\n", setupRecommendations.Select(recommendation =>
                $"{(recommendation.IsAlternative ? $"Alt. {++alternativeDiffNumber}: " : "▶ ")}{recommendation.Title}  (confianza {recommendation.Confidence})"));
        UpdateSetupSideLabels(player, report);

        // Voice: event logic decides, retained data stays silent.
        // On TIMING a setup recommendation is announced briefly (the
        // detail lives in SETUP); on SETUP the full VoiceText is spoken.
        // The anti-spam key stays the recommendation key either way, so
        // switching tabs never re-announces the same recommendation.
        var first = recommendations.FirstOrDefault();
        var behind = player?.OverallPosition is int playerPosition
            ? snapshot.Cars
                .Where(car => car.OverallPosition is int pos && pos > playerPosition)
                .OrderBy(car => car.OverallPosition)
                .FirstOrDefault()
            : null;
        var phrase = _voiceEvents.Observe(new EngineerVoiceInput(
            _engineerEnabled,
            _engineerVoiceEnabled,
            retained,
            layout,
            snapshot.SessionDetail,
            player?.OverallPosition,
            player?.CompletedLaps,
            player?.BestLap,
            first?.Key,
            first is { IsSetupChange: true } && _currentTab == "timing"
                ? "Nueva recomendación de ajuste en la pestaña setup."
                : first?.VoiceText,
            player?.IntervalGap?.Value,
            behind?.IntervalGap?.Value), now);
        if (phrase is not null)
            SpeakEngineer(phrase);
    }


    /// <summary>
    /// SETUP right column below actual→recomendado: your best sectors
    /// with rank and the theoretical lap, plus tyre compound/age,
    /// surface/inner temperatures, wear and live pressures. Every value
    /// is real telemetry or "—": nothing is invented when the source
    /// does not report it. Works with the engineer off (report null:
    /// sectors come straight from the player car).
    /// </summary>
    private void UpdateSetupSideLabels(
        CarTelemetry? player, EngineerSectorReport? report)
    {
        var sectorLines = new List<string>();
        for (var index = 0; index < 3; index++)
        {
            var best = report is not null
                ? report.Sectors[index].PlayerBest
                : index switch
                {
                    0 => player?.BestSector1Time,
                    1 => player?.BestSector2Time,
                    _ => player?.BestSector3Time
                };
            var rank = report?.Sectors[index].PlayerRank;
            var weak = report?.Sectors[index].IsWeakest == true;
            sectorLines.Add(
                $"S{index + 1}  {FormatSector(best)}" +
                (rank is int sectorRank ? $"  · P{sectorRank}" : string.Empty) +
                (weak ? "  ⚠ sector débil" : string.Empty));
        }

        var theoretical = report?.TheoreticalBestLap ??
            (player?.BestSector1Time is { } s1 && player.BestSector2Time is { } s2 &&
             player.BestSector3Time is { } s3
                ? s1 + s2 + s3
                : (TimeSpan?)null);
        sectorLines.Add(
            $"Vuelta teórica  {FormatLapTime(theoretical)}" +
            (player?.BestLap is not null
                ? $"  · tu mejor {FormatLapTime(player.BestLap)}"
                : string.Empty));
        SetupSectorLabel.Text = string.Join("\n", sectorLines);

        if (player is null)
        {
            SetupTyresLabel.Text = "La fuente no identifica tu coche.";
            return;
        }

        string Wheels(IReadOnlyList<double>? values, string format, string unit) =>
            values is { Count: 4 }
                ? string.Join(" · ", new[] { "FL", "FR", "RL", "RR" }
                    .Select((wheel, i) =>
                        $"{wheel} {values[i].ToString(format, CultureInfo.InvariantCulture)}{unit}"))
                : "—";
        var tyreLines = new List<string>
        {
            $"{player.TyreCompound ?? "—"}" +
            (player.TyreAgeLaps is int age ? $" · {TyreAgeText(age)}" : string.Empty),
            $"Superficie: {Wheels(player.TyreSurfaceTempsC, "0", "°C")}",
            $"Interior:   {Wheels(player.TyreInnerTempsC, "0", "°C")}",
            $"Desgaste:   {Wheels(player.TyreWearPercent, "0", "%")}",
            $"Presiones:  {Wheels(player.TyrePressuresBar, "0.00", " bar")}"
        };
        SetupTyresLabel.Text = string.Join("\n", tyreLines);
    }

    private void UpdateEngineerCenter(
        SessionSnapshot snapshot,
        EngineerSectorReport report,
        EngineerLayout layout,
        CarTelemetry? player)
    {
        EngineerCenterTitle.Text = layout switch
        {
            EngineerLayout.Qualifying => "▥  ANÁLISIS DE SECTORES · TU VUELTA",
            EngineerLayout.Race => "▥  TU CARRERA · SECTORES Y RITMO",
            EngineerLayout.Practice => "▥  PRÁCTICA · SECTORES Y TANDAS",
            _ => "▥  INGENIERO"
        };
        EngineerCenterPlayerLabel.Text = player is null
            ? string.Empty
            : $"● {DriverCode(player.Driver.DisplayName)} · Nº{player.RaceNumber?.ToString(CultureInfo.InvariantCulture) ?? "—"}" +
              (player.CompletedLaps is int laps ? $" · Vuelta {laps + 1}" : string.Empty);
        EngineerSetupPlayerLabel.Text = player is null
            ? string.Empty
            : $"● {DriverCode(player.Driver.DisplayName)} · Nº{player.RaceNumber?.ToString(CultureInfo.InvariantCulture) ?? "—"}";

        // Delta bars are against the pole car's sectors (like the mockup),
        // so a sector where Ivan beats the pole car's own sector goes
        // green to the left of zero; losing sectors go red to the right.
        var poleCar = snapshot.Cars
            .Where(car => car.BestLap is not null)
            .OrderBy(car => car.BestLap!.Value)
            .FirstOrDefault();
        var poleSectors = new TimeSpan?[]
        {
            poleCar?.BestSector1Time, poleCar?.BestSector2Time, poleCar?.BestSector3Time
        };
        EngineerDeltaReferenceLabel.Text = poleCar is null
            ? string.Empty
            : $"Referencia: {(layout == EngineerLayout.Race ? "mejor de carrera" : "pole")} {FormatLapTime(poleCar.BestLap)}";

        var timeLabels = new[] { EngineerSector1Time, EngineerSector2Time, EngineerSector3Time };
        var noteLabels = new[] { EngineerSector1Note, EngineerSector2Note, EngineerSector3Note };
        var chips = new[] { EngineerSector1Chip, EngineerSector2Chip, EngineerSector3Chip };
        var cards = new[] { EngineerSectorCard1, EngineerSectorCard2, EngineerSectorCard3 };
        var poleLabels = new[] { EngineerSector1Pole, EngineerSector2Pole, EngineerSector3Pole };
        var sparks = new[] { EngineerSpark1, EngineerSpark2, EngineerSpark3 };
        var bars = new[] { EngineerDeltaBar1, EngineerDeltaBar2, EngineerDeltaBar3 };
        var deltaLabels = new[] { EngineerDeltaLabel1, EngineerDeltaLabel2, EngineerDeltaLabel3 };
        var deltas = new double?[3];
        for (var index = 0; index < 3; index++)
        {
            var sector = report.Sectors[index];
            deltas[index] = sector.PlayerBest is not null && poleSectors[index] is not null
                ? (sector.PlayerBest.Value - poleSectors[index]!.Value).TotalSeconds
                : sector.DeltaToAbsoluteBest?.TotalSeconds;
        }

        var maxDelta = Math.Max(0.4,
            deltas.Select(delta => Math.Abs(delta ?? 0)).DefaultIfEmpty(0.4).Max());
        for (var index = 0; index < 3; index++)
        {
            var sector = report.Sectors[index];
            timeLabels[index].Text = FormatSector(sector.PlayerBest);
            // F1 sector pattern, same as the tower: purple = session
            // best, green = personal best, yellow = slower. A purple
            // sector must never render green just for not being weakest.
            var sectorColour = player is null
                ? SectorColour.Unknown
                : EngineerSectorAnalyzer.ColourForValue(
                    player, index + 1, sector.PlayerBest, report);
            var accent = SectorBrush(sectorColour);
            cards[index].BorderBrush = sector.PlayerBest is null ? PanelBorderBrushFallback : accent;
            chips[index].Background = sectorColour switch
            {
                SectorColour.Purple => new SolidColorBrush(Color.FromRgb(0x2E, 0x1A, 0x47)),
                SectorColour.Yellow => new SolidColorBrush(Color.FromRgb(0x3A, 0x2E, 0x08)),
                _ => new SolidColorBrush(Color.FromRgb(0x12, 0x3B, 0x2A))
            };
            noteLabels[index].Text = sector.PlayerBest is null
                ? "sin datos: completa una vuelta"
                : $"{(sector.IsWeakest ? "⚠ " : "✓ ")}{(sector.PlayerRank is int rank ? $"P{rank}" : "—")}" +
                  (sector.IsStrongest ? " · tu mejor sector" : string.Empty) +
                  (sector.IsWeakest && deltas[index] is double weakDelta
                      ? $" · pierdes {weakDelta.ToString("0.000", CultureInfo.InvariantCulture)} con la pole"
                      : string.Empty);
            poleLabels[index].Text = sector.AbsoluteBest is not null
                ? $"{FormatSector(sector.AbsoluteBest)} mejor del sector"
                : string.Empty;
            DrawSparkline(sparks[index], index, sector.PlayerBest, accent);

            var delta = deltas[index];
            deltaLabels[index].Text = delta is double value
                ? (value >= 0 ? "+" : "-") +
                  Math.Abs(value).ToString("0.000", CultureInfo.InvariantCulture)
                : "—";
            deltaLabels[index].Foreground = delta is double d && d > 0.02 ? RedBrush : GreenBrush;
            // Divergent bar: the border lives in the right half column for
            // positive deltas; for negative ones it is moved to the left
            // half and right-aligned against the zero line.
            var bar = bars[index];
            // Two-column TIMING (tower | centre): the delta half-column
            // is roughly a fifth of the panel; keep bars inside it.
            var halfWidth = Math.Max(60, (EngineerPanel.ActualWidth * 0.20) - 60);
            bar.Width = delta is double deltaValue
                ? Math.Clamp(Math.Abs(deltaValue) / maxDelta, 0, 1) * halfWidth
                : 0;
            if (delta is double negative && negative < 0)
            {
                Grid.SetColumn(bar, 1);
                bar.HorizontalAlignment = HorizontalAlignment.Right;
                bar.Background = GreenBrush;
            }
            else
            {
                Grid.SetColumn(bar, 2);
                bar.HorizontalAlignment = HorizontalAlignment.Left;
                bar.Background = RedBrush;
            }
        }

        EngineerTheoreticalTime.Text = FormatLapTime(report.TheoreticalBestLap);
        EngineerTheoreticalNote.Text =
            report.TheoreticalBestLap is not null && report.PlayerBestLap is not null
                ? $"{(report.TheoreticalBestLap.Value - report.PlayerBestLap.Value).TotalSeconds.ToString("0.000", CultureInfo.InvariantCulture)} vs tu mejor"
                : string.Empty;
        EngineerPlayerBestTime.Text = FormatLapTime(report.PlayerBestLap);
        EngineerPlayerBestNote.Text = player?.CompletedLaps is int completed
            ? $"Vuelta {completed} completada(s)"
            : string.Empty;
        EngineerPoleHeader.Text = layout == EngineerLayout.Race ? "MEJOR DE CARRERA" : "POLE";
        EngineerPoleTime.Text = FormatLapTime(report.SessionBestLap);
        EngineerPoleNote.Text = poleCar is null
            ? string.Empty
            : $"{DriverCode(poleCar.Driver.DisplayName)} · {FormatLapTime(poleCar.BestLap)} ♛";
        EngineerDetailLabel.Text = layout switch
        {
            EngineerLayout.Race => RaceDetail(snapshot, player),
            EngineerLayout.Practice => PracticeDetail(snapshot, player),
            EngineerLayout.Qualifying => QualifyingDetail(snapshot, report, player),
            _ => "Sesión sin tipo claro: torre y setup con los datos disponibles; " +
                 "en cuanto la fuente declare práctica, clasificación o carrera, el diseño cambiará solo."
        };
        DrawEngineerMiniMap(snapshot, report, player);
        DrawTopOutline(snapshot);
    }

    private static readonly Brush PanelBorderBrushFallback =
        FrozenBrush(0x24, 0x56, 0x7D);

    private readonly List<double>[] _sectorBestHistory =
        { new(), new(), new() };
    private string? _sectorHistorySessionKey;

    /// <summary>
    /// Sparkline of how Ivan's best sector has evolved this session (each
    /// point is a new personal best sector). Flat honest line until there
    /// are at least two improvements to draw.
    /// </summary>
    private void DrawSparkline(Canvas canvas, int sectorIndex, TimeSpan? playerBest, Brush accent)
    {
        canvas.Children.Clear();
        if (playerBest is not null)
        {
            var history = _sectorBestHistory[sectorIndex];
            var seconds = playerBest.Value.TotalSeconds;
            if (history.Count == 0 || seconds < history[^1] - 0.001)
                history.Add(seconds);
            if (history.Count > 40)
                history.RemoveAt(0);
        }

        var width = canvas.ActualWidth > 40 ? canvas.ActualWidth : 220;
        var height = 34.0;
        var historyPoints = _sectorBestHistory[sectorIndex];
        var points = new PointCollection();
        if (historyPoints.Count < 2)
        {
            points.Add(new Point(2, height - 8));
            points.Add(new Point(width - 2, height - 8));
        }
        else
        {
            var min = historyPoints.Min();
            var max = historyPoints.Max();
            var range = Math.Max(0.05, max - min);
            for (var i = 0; i < historyPoints.Count; i++)
            {
                var x = 2 + (width - 4) * i / (historyPoints.Count - 1);
                var y = 4 + (height - 10) * (historyPoints[i] - min) / range;
                points.Add(new Point(x, y));
            }
        }

        canvas.Children.Add(new Polyline
        {
            Points = points,
            Stroke = accent,
            StrokeThickness = 1.6
        });
    }

    /// <summary>
    /// Three-letter driver code like the mockup tower (LEC, VER, HAD):
    /// last word of the name, letters only, upper-case. The full surname
    /// stays underneath in the row.
    /// </summary>
    internal static string DriverCode(string displayName)
    {
        var words = displayName.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        var surname = words.Length > 0 ? words[^1] : displayName;
        var letters = new string(surname.Where(char.IsLetter).ToArray());
        if (letters.Length == 0)
            letters = new string(displayName.Where(char.IsLetter).ToArray());
        return (letters.Length >= 3 ? letters[..3] : letters).ToUpperInvariant();
    }

    private string QualifyingDetail(
        SessionSnapshot snapshot, EngineerSectorReport report, CarTelemetry? player)
    {
        var lines = new List<string>();
        if (player?.OverallPosition is int position)
            lines.Add($"Posición P{position} de {snapshot.Cars.Count}" +
                      (report.EliminationCutPosition is int cut
                          ? position <= cut
                              ? $" · dentro del corte P{cut}"
                              : $" · FUERA del corte P{cut}"
                          : string.Empty));
        lines.Add($"Tiempo restante: {FormatClock(snapshot.SessionTimeRemaining)}");
        lines.Add($"Neumático: {player?.TyreCompound ?? "—"}" +
                  (player?.TyreAgeLaps is int age ? $" · {TyreAgeText(age)}" : string.Empty));
        lines.Add("Mapa y posiciones exactas siguen en la pestaña MAPA; aquí manda la timetable de sectores.");
        return string.Join("\n", lines);
    }

    private string RaceDetail(SessionSnapshot snapshot, CarTelemetry? player)
    {
        if (player is null)
            return "La fuente no identifica tu coche.";
        var ahead = Neighbour(snapshot, player, ahead: true);
        var behind = Neighbour(snapshot, player, ahead: false);
        var lapsRemaining = snapshot.TotalLaps is int total && player.CompletedLaps is int completed
            ? total - completed
            : (int?)null;
        var lines = new List<string>
        {
            $"Posición P{player.OverallPosition?.ToString(CultureInfo.InvariantCulture) ?? "—"}" +
            (lapsRemaining is int remaining ? $" · quedan {remaining} vueltas" : string.Empty),
            ahead is null
                ? "Delante: — (líder o sin dato)"
                : $"Delante: P{ahead.OverallPosition} {ahead.Driver.DisplayName} · {FormatGapValue(player.IntervalGap)}" +
                  TyreText(ahead),
            behind is null
                ? "Detrás: —"
                : $"Detrás: P{behind.OverallPosition} {behind.Driver.DisplayName} · {FormatGapValue(behind.IntervalGap)}" +
                  TyreText(behind),
            $"Tu neumático: {player.TyreCompound ?? "—"}" +
            (player.TyreAgeLaps is int age ? $" · {TyreAgeText(age)}" : string.Empty) +
            (player.PitStops is int stops ? $" · {stops} parada(s)" : string.Empty),
            $"Combustible: {(player.FuelInTankKg is double fuel ? $"{fuel:0.0} kg" : "—")}" +
            (player.FuelRemainingLaps is double fuelLaps ? $" · ~{fuelLaps:0.0} vueltas" : string.Empty),
            $"Reparto de freno actual: {(player.FrontBrakeBiasPercent is int bias ? $"{bias}%" : "—")}",
            PaceText(snapshot)
        };
        if (player.TyreAgeLaps is int tyreAge && tyreAge >= 20 && lapsRemaining is int left && left > 5)
            lines.Add("Ventana de parada: abierta (estimación por edad de neumático; sin tráfico calculado).");
        return string.Join("\n", lines);
    }

    private string PracticeDetail(SessionSnapshot snapshot, CarTelemetry? player)
    {
        var lines = new List<string>
        {
            $"Vueltas completadas: {player?.CompletedLaps?.ToString(CultureInfo.InvariantCulture) ?? "—"}" +
            $" · mejor {FormatLapTime(player?.BestLap)} · última {FormatLapTime(player?.LastLap)}",
            $"Neumático: {player?.TyreCompound ?? "—"}" +
            (player?.TyreAgeLaps is int age ? $" · {TyreAgeText(age)}" : string.Empty) +
            (player?.FuelInTankKg is double fuel ? $" · combustible {fuel:0.0} kg" : string.Empty),
            PaceText(snapshot),
            "Compara tandas: cambia una cosa cada salida y el ingeniero te dirá si el sector mejoró."
        };
        return string.Join("\n", lines);
    }

    private static string PaceText(SessionSnapshot snapshot)
    {
        var history = snapshot.PlayerLapHistory;
        if (history.Count == 0)
            return "Ritmo: sin vueltas completadas todavía.";
        var last = history.Skip(Math.Max(0, history.Count - 5)).ToArray();
        return "Últimas vueltas: " + string.Join(" · ", last.Select(lap => FormatLapTime(lap)));
    }

    private static string TyreText(CarTelemetry car) =>
        car.TyreCompound is null
            ? string.Empty
            : $" · {car.TyreCompound}{(car.TyreAgeLaps is int age ? $" {age}v" : string.Empty)}";

    private static CarTelemetry? Neighbour(SessionSnapshot snapshot, CarTelemetry player, bool ahead)
    {
        if (player.OverallPosition is not int position)
            return null;
        return ahead
            ? snapshot.Cars
                .Where(car => car.OverallPosition is int pos && pos < position)
                .OrderByDescending(car => car.OverallPosition)
                .FirstOrDefault()
            : snapshot.Cars
                .Where(car => car.OverallPosition is int pos && pos > position)
                .OrderBy(car => car.OverallPosition)
                .FirstOrDefault();
    }

    private static string TyreAgeText(int age) =>
        age == 1 ? "1 vuelta" : $"{age} vueltas";

    private static string FormatSignal(double? value, string format) => value is double number
        ? number.ToString(format, CultureInfo.InvariantCulture)
        : "—";

    private static string FormatSector(TimeSpan? time) =>
        time is null
            ? "—"
            : time.Value.TotalMinutes >= 1
                ? FormatLapTime(time)
                : time.Value.TotalSeconds.ToString("0.000", CultureInfo.InvariantCulture);

    private static Brush SectorBrush(SectorColour colour) => colour switch
    {
        SectorColour.Purple => PurpleBrush,
        SectorColour.Green => GreenBrush,
        SectorColour.Yellow => YellowBrush,
        _ => GreyBrush
    };

    // ---- Setup sheet with visual sliders (read-only, like the mockup) ----

    private string? _setupSheetKey;

    /// <summary>
    /// Rebuilds the setup sheet only when the setup or the highlighted
    /// parameter changes, so the 4 Hz engineer refresh never churns the
    /// visual tree. Sliders are read-only indicators: Ivan applies any
    /// adjustment in the garage, telemetry cannot write to the game.
    /// </summary>
    private void UpdateSetupSheet(CarSetup? setup, CarTelemetry? player, string? highlight)
    {
        var key = setup is null
            ? $"none|{highlight}"
            : $"{setup}|{string.Join(",", setup.TyrePressuresPsi)}|{highlight}|{player?.FrontBrakeBiasPercent}|{player?.FuelInTankKg:0.0}";
        if (key == _setupSheetKey)
            return;
        _setupSheetKey = key;
        EngineerSetupGroups.Children.Clear();
        EngineerSetupEmptyLabel.Visibility =
            setup is null ? Visibility.Visible : Visibility.Collapsed;
        if (setup is null)
            return;

        void Group(string title)
        {
            EngineerSetupGroups.Children.Add(new TextBlock
            {
                Text = title,
                FontSize = 11,
                FontWeight = FontWeights.Bold,
                Foreground = new SolidColorBrush(Color.FromRgb(0xA9, 0xC6, 0xE2)),
                Margin = new Thickness(0, 12, 0, 4)
            });
        }

        void Slider(string parameter, string label, double value, double min, double max,
            string valueText)
        {
            var highlighted = highlight == parameter;
            var grid = new Grid { Margin = new Thickness(0, 1, 0, 1) };
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(128) });
            grid.ColumnDefinitions.Add(new ColumnDefinition());
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(58) });
            grid.Children.Add(new TextBlock
            {
                Text = (highlighted ? "▶ " : string.Empty) + label,
                FontSize = 12,
                Foreground = highlighted ? CyanBrush : Brushes.White,
                FontWeight = highlighted ? FontWeights.Bold : FontWeights.Normal,
                VerticalAlignment = VerticalAlignment.Center
            });
            var track = new Grid
            {
                Height = 22,
                Margin = new Thickness(8, 0, 8, 0),
                VerticalAlignment = VerticalAlignment.Center
            };
            track.Children.Add(new Border
            {
                Height = 4,
                CornerRadius = new CornerRadius(2),
                Background = new SolidColorBrush(Color.FromRgb(0x16, 0x32, 0x4F)),
                VerticalAlignment = VerticalAlignment.Center
            });
            var fraction = max > min ? Math.Clamp((value - min) / (max - min), 0, 1) : 0;
            var fill = new Border
            {
                Height = 4,
                CornerRadius = new CornerRadius(2),
                Background = CyanBrush,
                HorizontalAlignment = HorizontalAlignment.Left,
                VerticalAlignment = VerticalAlignment.Center
            };
            var knob = new Ellipse
            {
                Width = 13,
                Height = 13,
                Fill = CyanBrush,
                HorizontalAlignment = HorizontalAlignment.Left,
                VerticalAlignment = VerticalAlignment.Center
            };
            track.Children.Add(fill);
            track.Children.Add(knob);
            track.SizeChanged += (_, _) =>
            {
                var width = Math.Max(0, track.ActualWidth);
                fill.Width = width * fraction;
                knob.Margin = new Thickness(
                    Math.Clamp(width * fraction - 6, 0, Math.Max(0, width - 13)), 0, 0, 0);
            };
            Grid.SetColumn(track, 1);
            grid.Children.Add(track);
            var valueBox = new Border
            {
                Background = new SolidColorBrush(Color.FromRgb(0x0B, 0x1E, 0x33)),
                BorderBrush = highlighted
                    ? CyanBrush
                    : new SolidColorBrush(Color.FromRgb(0x24, 0x56, 0x7D)),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(4),
                Padding = new Thickness(4, 2, 4, 2),
                Child = new TextBlock
                {
                    Text = valueText,
                    FontFamily = new FontFamily("Cascadia Mono, Consolas"),
                    FontSize = 12,
                    HorizontalAlignment = HorizontalAlignment.Center
                }
            };
            Grid.SetColumn(valueBox, 2);
            grid.Children.Add(valueBox);
            EngineerSetupGroups.Children.Add(grid);
        }

        string Int(int value) => value.ToString(CultureInfo.InvariantCulture);
        string Dec(double value, string format) =>
            value.ToString(format, CultureInfo.InvariantCulture);

        Group("AERODINÁMICA");
        Slider("Alerón delantero", "Alerón delantero", setup.FrontWing, 0, 50, Int(setup.FrontWing));
        Slider("Alerón trasero", "Alerón trasero", setup.RearWing, 0, 50, Int(setup.RearWing));
        if (setup.NextFrontWing is double nextWing &&
            Math.Abs(nextWing - setup.FrontWing) > 0.5)
        {
            EngineerSetupGroups.Children.Add(new TextBlock
            {
                Text = $"Alerón delantero tras la próxima parada: {Dec(nextWing, "0")}",
                FontSize = 11,
                Foreground = GreyBrush,
                Margin = new Thickness(0, 2, 0, 0)
            });
        }

        Group("DIFERENCIAL");
        Slider("Diferencial con gas", "Con gas", setup.DifferentialOnThrottlePercent, 0, 100,
            $"{setup.DifferentialOnThrottlePercent}%");
        Slider("Diferencial sin gas", "Sin gas", setup.DifferentialOffThrottlePercent, 0, 100,
            $"{setup.DifferentialOffThrottlePercent}%");

        Group("GEOMETRÍA");
        Slider("Caída delantera", "Caída del.", setup.FrontCamberDegrees, -4, -1,
            $"{Dec(setup.FrontCamberDegrees, "0.00")}°");
        Slider("Caída trasera", "Caída tras.", setup.RearCamberDegrees, -3, 0,
            $"{Dec(setup.RearCamberDegrees, "0.00")}°");
        Slider("Convergencia delantera", "Convergencia del.", setup.FrontToeDegrees, 0, 0.3,
            $"{Dec(setup.FrontToeDegrees, "0.00")}°");
        Slider("Convergencia trasera", "Convergencia tras.", setup.RearToeDegrees, 0, 0.4,
            $"{Dec(setup.RearToeDegrees, "0.00")}°");

        Group("SUSPENSIÓN");
        Slider("Suspensión delantera", "Suspensión del.", setup.FrontSuspension, 0, 50,
            Int(setup.FrontSuspension));
        Slider("Suspensión trasera", "Suspensión tras.", setup.RearSuspension, 0, 50,
            Int(setup.RearSuspension));
        Slider("Barra estabilizadora delantera", "Barra del.", setup.FrontAntiRollBar, 0, 20,
            Int(setup.FrontAntiRollBar));
        Slider("Barra estabilizadora trasera", "Barra tras.", setup.RearAntiRollBar, 0, 20,
            Int(setup.RearAntiRollBar));
        Slider("Altura delantera", "Altura del.", setup.FrontRideHeight, 0, 60,
            Int(setup.FrontRideHeight));
        Slider("Altura trasera", "Altura tras.", setup.RearRideHeight, 0, 80,
            Int(setup.RearRideHeight));

        Group("FRENOS");
        Slider("Presión de freno", "Presión freno", setup.BrakePressurePercent, 80, 100,
            $"{setup.BrakePressurePercent}%");
        var liveBias = player?.FrontBrakeBiasPercent;
        Slider("Reparto de freno", "Reparto", liveBias ?? setup.BrakeBiasPercent, 45, 65,
            $"{liveBias ?? setup.BrakeBiasPercent}%");
        if (setup.EngineBrakingPercent is int engineBraking)
            Slider("Freno motor", "Freno motor", engineBraking, 0, 100, $"{engineBraking}%");

        Group("PRESIONES NEUMÁTICOS (psi)");
        var psi = setup.TyrePressuresPsi;
        if (psi.Count == 4)
        {
            var pressureGrid = new UniformGrid { Columns = 4 };
            string[] labels = { "FL", "FR", "RL", "RR" };
            for (var wheel = 0; wheel < 4; wheel++)
            {
                var highlighted = highlight is not null &&
                    highlight.StartsWith("Presión", StringComparison.Ordinal) &&
                    ((highlight.Contains("delantera") && wheel < 2) ||
                     (highlight.Contains("trasera") && wheel >= 2));
                pressureGrid.Children.Add(new Border
                {
                    Background = new SolidColorBrush(Color.FromRgb(0x0F, 0x24, 0x3D)),
                    BorderBrush = highlighted
                        ? CyanBrush
                        : new SolidColorBrush(Color.FromRgb(0x24, 0x56, 0x7D)),
                    BorderThickness = new Thickness(1),
                    CornerRadius = new CornerRadius(6),
                    Padding = new Thickness(8, 6, 8, 6),
                    Margin = new Thickness(wheel == 0 ? 0 : 4, 0, wheel == 3 ? 0 : 4, 0),
                    Child = new StackPanel
                    {
                        Children =
                        {
                            new TextBlock
                            {
                                Text = "◉ " + labels[wheel],
                                FontSize = 11,
                                Foreground = GreyBrush,
                                HorizontalAlignment = HorizontalAlignment.Center
                            },
                            new TextBlock
                            {
                                Text = Dec(psi[wheel], "0.0"),
                                FontFamily = new FontFamily("Cascadia Mono, Consolas"),
                                FontSize = 15,
                                FontWeight = FontWeights.Bold,
                                HorizontalAlignment = HorizontalAlignment.Center
                            }
                        }
                    }
                });
            }

            EngineerSetupGroups.Children.Add(pressureGrid);
        }

        Group("COMBUSTIBLE");
        var fuelKg = player?.FuelInTankKg ?? setup.FuelLoadKg;
        var fuelGrid = new Grid();
        fuelGrid.ColumnDefinitions.Add(new ColumnDefinition());
        fuelGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(76) });
        var fuelTrack = new Grid { Height = 18, VerticalAlignment = VerticalAlignment.Center };
        fuelTrack.Children.Add(new Border
        {
            Height = 6,
            CornerRadius = new CornerRadius(3),
            Background = new SolidColorBrush(Color.FromRgb(0x16, 0x32, 0x4F)),
            VerticalAlignment = VerticalAlignment.Center
        });
        var fuelFill = new Border
        {
            Height = 6,
            CornerRadius = new CornerRadius(3),
            Background = CyanBrush,
            HorizontalAlignment = HorizontalAlignment.Left,
            VerticalAlignment = VerticalAlignment.Center
        };
        fuelTrack.Children.Add(fuelFill);
        fuelTrack.SizeChanged += (_, _) =>
            fuelFill.Width = Math.Max(0, fuelTrack.ActualWidth) *
                             Math.Clamp(fuelKg / 110.0, 0, 1);
        fuelGrid.Children.Add(fuelTrack);
        var fuelLabel = new TextBlock
        {
            Text = $"{Dec(fuelKg, "0.0")} kg",
            FontFamily = new FontFamily("Cascadia Mono, Consolas"),
            FontSize = 13,
            FontWeight = FontWeights.Bold,
            HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Center
        };
        Grid.SetColumn(fuelLabel, 1);
        fuelGrid.Children.Add(fuelLabel);
        EngineerSetupGroups.Children.Add(fuelGrid);
    }

    // ---- Mini-map with sectors + top-bar outline ----

    private IReadOnlyList<TReS.TrackData.TrackCoordinate>? _miniMapPoints;
    private string? _miniMapKey;
    private TReS.TrackData.TrackDefinition? _miniMapDefinition;

    private IReadOnlyList<TReS.TrackData.TrackCoordinate>? OutlinePoints(SessionSnapshot snapshot)
    {
        var key = $"{snapshot.SimulatorId}|{snapshot.TrackId}|{snapshot.TrackName}|{snapshot.TrackLayout}";
        // Never cache the outline by circuit key alone: when learning
        // closes a lap the catalog reloads with a new definition for the
        // same circuit, and a key-only cache kept drawing the old,
        // deformed outline in the mini-map while MAPA showed the new
        // one (Ivan, Catalunya). Resolve the definition every draw
        // (4 Hz) and cache only while it is the same object.
        if (_screenshotPath is null &&
            _trackCatalog.TryGet(snapshot.SimulatorId, snapshot.TrackId,
                snapshot.TrackName, snapshot.TrackLayout, out var current) &&
            current is not null && current.Centerline.Count >= 20)
        {
            if (key == _miniMapKey && ReferenceEquals(current, _miniMapDefinition) &&
                _miniMapPoints is not null)
                return _miniMapPoints;
            _miniMapKey = key;
            _miniMapDefinition = current;
            _miniMapPoints = current.Centerline;
            return _miniMapPoints;
        }
        if (key == _miniMapKey && _miniMapPoints is not null && _screenshotPath is not null)
            return _miniMapPoints;
        _miniMapKey = key;
        _miniMapDefinition = null;
        if (_screenshotPath is not null)
        {
            // Demo outline for screenshot review only; never persisted.
            var demo = new List<TReS.TrackData.TrackCoordinate>();
            for (var i = 0; i < 220; i++)
            {
                var point = DemoTrackPoint(i / 220.0);
                demo.Add(new TReS.TrackData.TrackCoordinate(point.X, point.Z));
            }

            _miniMapPoints = demo;
            return _miniMapPoints;
        }

        _miniMapPoints = null;
        return _miniMapPoints;
    }

    private static List<Point> ProjectPoints(
        IReadOnlyList<TReS.TrackData.TrackCoordinate> points, double width, double height,
        double margin)
    {
        var minX = points.Min(point => point.X);
        var maxX = points.Max(point => point.X);
        var minY = points.Min(point => point.Y);
        var maxY = points.Max(point => point.Y);
        var scale = Math.Min(
            (width - margin * 2) / Math.Max(1, maxX - minX),
            (height - margin * 2) / Math.Max(1, maxY - minY));
        var offsetX = (width - (maxX - minX) * scale) / 2;
        var offsetY = (height - (maxY - minY) * scale) / 2;
        // Decimate to at most ~320 points: redrawn at 4 Hz, never 60 Hz.
        var step = Math.Max(1, points.Count / 320);
        var projected = new List<Point>();
        for (var i = 0; i < points.Count; i += step)
        {
            projected.Add(new Point(
                offsetX + (points[i].X - minX) * scale,
                // World Y grows north; canvas Y grows south.
                height - (offsetY + (points[i].Y - minY) * scale)));
        }

        return projected;
    }

    /// <summary>
    /// Mini-map from the learned/catalogued outline, coloured by sector
    /// strength, with rival dots and Ivan marked TÚ at his real lap
    /// progress. Without an outline it says so instead of inventing a
    /// circuit shape.
    /// </summary>
    private void DrawEngineerMiniMap(
        SessionSnapshot snapshot, EngineerSectorReport report, CarTelemetry? player)
    {
        EngineerMiniMapTitle.Text =
            $"◎  MAPA · {(snapshot.TrackName ?? "circuito").ToUpperInvariant()}";
        EngineerMiniMap.Children.Clear();
        var points = OutlinePoints(snapshot);
        var width = EngineerMiniMap.ActualWidth;
        var height = EngineerMiniMap.ActualHeight;
        if (points is null || width < 60 || height < 60)
        {
            EngineerMiniMapLegend.Text = points is null
                ? "Aprendiendo circuito: da una vuelta completa y el trazado aparecerá aquí."
                : string.Empty;
            if (points is not null)
            {
                // Canvas not laid out yet; next 4 Hz refresh draws it.
                EngineerMiniMapLegend.Text = "● S1  ● S2  ● S3";
            }

            return;
        }

        // Same map as MAPA/TIMING (TrackMapStyle): blueprint grid, glow +
        // cyan closed outline, uniform scale. Sector strength stays in the
        // legend/cards, not as a different green/yellow circuit shape.
        EngineerMiniMap.Background = TrackMapStyle.Background;
        if (!TrackMapStyle.TryViewport(points, width, height, out var viewport, margin: 14))
            return;
        TrackMapStyle.AddGrid(EngineerMiniMap, width, height);
        TrackMapStyle.AddOutline(EngineerMiniMap, viewport, points, closed: true);

        foreach (var car in snapshot.Cars)
        {
            // Exact XY when the source gives it; otherwise arc-length
            // projection by lap progress (never by point index).
            TrackCoordinate? coordinate = null;
            var world = car.WorldPosition ?? car.Position;
            var definition = _miniMapDefinition;
            // Same placement as MAPA: calibration transform when the
            // definition has one, raw XY only for learned outlines, and
            // lap-progress fallback when the XY is implausible on this
            // circuit (paused/menu origin stack) instead of clipping
            // every marker outside the mini-map.
            if (world is { Kind: PositionKind.World3D, X: double wx, Y: double wy, Z: double wz } &&
                definition?.Calibration is not null &&
                TrackMapTransform.TryCreate(definition.Calibration, out var transform) &&
                transform is not null &&
                transform.TryProject(wx, wy, wz, out var calibrated))
                coordinate = calibrated;
            else if (world is { Kind: PositionKind.World3D, X: double rx, Z: double rz } &&
                     definition is { IsLearnedOutline: true })
                coordinate = new TrackCoordinate(rx, rz);
            if (coordinate is TrackCoordinate exact &&
                !TrackMapProjection.IsPlausibleOnTrack(points, exact))
                coordinate = null;
            if (coordinate is null && car.LapProgress is double progress &&
                definition is not null &&
                TrackMapProjection.TryProjectProgress(definition, progress, out var projectedPoint))
                coordinate = projectedPoint;
            if (coordinate is not TrackCoordinate at)
                continue;
            var point = TrackMapStyle.ToCanvas(viewport, at);
            var isPlayer = car.IsPlayer;
            var size = isPlayer ? 24d : car.OverallPosition == 1 ? 20d : 18d;
            var dot = new Ellipse
            {
                Width = size,
                Height = size,
                Fill = GetCarBrush(car),
                Stroke = isPlayer ? CyanBrush : car.OverallPosition == 1 ? GoldBrush : MarkerStrokeBrush,
                StrokeThickness = isPlayer || car.OverallPosition == 1 ? 2.5 : 1.5
            };
            Canvas.SetLeft(dot, point.X - size / 2);
            Canvas.SetTop(dot, point.Y - size / 2);
            EngineerMiniMap.Children.Add(dot);
            var label = new TextBlock
            {
                Text = car.OverallPosition?.ToString(CultureInfo.InvariantCulture) ?? "—",
                Foreground = MarkerLabelBrush, FontSize = 10, FontWeight = FontWeights.Bold,
                Width = size, TextAlignment = TextAlignment.Center, IsHitTestVisible = false
            };
            Canvas.SetLeft(label, Math.Clamp(point.X - size / 2, 0, Math.Max(0, width - size)));
            Canvas.SetTop(label, Math.Clamp(point.Y - 7, 0, Math.Max(0, height - 14)));
            EngineerMiniMap.Children.Add(label);
            if (isPlayer)
            {
                var name = new TextBlock
                {
                    Text = car.Driver.DisplayName, Foreground = CyanBrush,
                    FontSize = 11, FontWeight = FontWeights.Bold, IsHitTestVisible = false
                };
                var nameWidth = Math.Max(40, name.Text.Length * 7 + 8);
                var nameX = point.X + size / 2 + 4;
                if (nameX + nameWidth > width)
                    nameX = Math.Max(0, point.X - size / 2 - 4 - nameWidth);
                Canvas.SetLeft(name, nameX);
                Canvas.SetTop(name, Math.Clamp(point.Y - 8, 0, Math.Max(0, height - 16)));
                EngineerMiniMap.Children.Add(name);
            }
        }

        var weakest = report.WeakestSector;
        EngineerMiniMapLegend.Text =
            "Mismo mapa que MAPA · ● S1  ● S2  ● S3" +
            (weakest is not null ? $"   ⚠ Sector débil: S{weakest.Sector}" : string.Empty);
    }

    private string? _topOutlineKey;

    private void DrawTopOutline(SessionSnapshot snapshot)
    {
        var points = OutlinePoints(snapshot);
        var key = _miniMapKey + "|" + (points?.Count ?? 0);
        if (key == _topOutlineKey)
            return;
        _topOutlineKey = key;
        TopOutlineCanvas.Children.Clear();
        if (points is null)
            return;
        var projected = ProjectPoints(points, 74, 34, 3);
        var collection = new PointCollection(projected) { projected[0] };
        TopOutlineCanvas.Children.Add(new Polyline
        {
            Points = collection,
            Stroke = TrackMapStyle.Line,
            StrokeThickness = 1.6,
            StrokeLineJoin = PenLineJoin.Round
        });
    }

    // ---- Engineer buttons: Lo pruebo / Descartar / Registrar cambio ----

    private SessionSnapshot? _lastEngineerSnapshot;
    private PlayerDrivingSignals? _lastEngineerSignals;
    private string? _dismissedRecommendationKey;
    private string? _acknowledgedRecommendationKey;

    private void OnEngineerTryClicked(object sender, RoutedEventArgs e)
    {
        if (_lastEngineerSnapshot is null)
            return;
        _setupChanges.MarkReference(
            _lastEngineerSnapshot, DateTimeOffset.UtcNow, _lastEngineerSignals);
        _acknowledgedRecommendationKey = _currentPrincipalKey;
        _lastEngineerRefreshUtc = DateTimeOffset.MinValue;
        if (!_isClosing)
            RefreshDashboard();
    }

    private void OnEngineerDismissClicked(object sender, RoutedEventArgs e)
    {
        _dismissedRecommendationKey = _currentPrincipalKey;
        _lastEngineerRefreshUtc = DateTimeOffset.MinValue;
        if (!_isClosing)
            RefreshDashboard();
    }

    private void OnEngineerRegisterChangeClicked(object sender, RoutedEventArgs e) =>
        OnEngineerTryClicked(sender, e);

    private string? _currentPrincipalKey;

}
