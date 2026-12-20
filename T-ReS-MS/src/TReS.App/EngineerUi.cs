using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Globalization;
using System.Linq;
using System.Windows;
using System.Windows.Media;
using TReS.Domain;
using TReS.Telemetry;

namespace TReS.App;

/// <summary>
/// Engineer mode UI: when INGENIERO is on, the TIMING tab is replaced by
/// the engineer layout for the current session (qualifying tower with
/// sectors, race gaps/strategy, practice stints/setup), automatically and
/// without changing tab. Text refreshes at most at 4 Hz; the 60 Hz map in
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

    private readonly ObservableCollection<EngineerRowViewModel> _engineerRows = new();
    private readonly SetupChangeTracker _setupChanges = new();
    private readonly EngineerVoiceEvents _voiceEvents = new();
    private EngineerVoiceService? _voiceService;
    private bool _engineerEnabled;
    private bool _initializingEngineer;
    private bool _engineerVoiceEnabled;
    private string _currentTab = "timing";
    private DateTimeOffset _lastEngineerRefreshUtc = DateTimeOffset.MinValue;
    private EngineerLayout _lastEngineerLayout = EngineerLayout.Neutral;

    private void InitializeEngineer()
    {
        EngineerTowerItems.ItemsSource = _engineerRows;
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

    /// <summary>Engineer replaces TIMING only; other tabs keep their views.</summary>
    private void UpdateEngineerVisibility()
    {
        var showEngineer = _engineerEnabled && _currentTab == "timing";
        EngineerPanel.Visibility = showEngineer ? Visibility.Visible : Visibility.Collapsed;
        if (_currentTab == "timing")
            MainPanelsGrid.Visibility = showEngineer ? Visibility.Collapsed : Visibility.Visible;
    }

    private void UpdateEngineer(SessionSnapshot? snapshot, bool retained, DateTimeOffset now)
    {
        if (!_engineerEnabled)
            return;
        if (now - _lastEngineerRefreshUtc < EngineerRefreshInterval && snapshot is not null)
            return;
        _lastEngineerRefreshUtc = now;

        if (snapshot is null)
        {
            EngineerTowerTitle.Text = "TORRE · INGENIERO";
            EngineerCenterTitle.Text = "INGENIERO · ESPERANDO TELEMETRÍA";
            EngineerDetailLabel.Text =
                $"Esperando telemetría…\n{ListeningText()}\n" +
                "En cuanto haya sesión, el diseño se pondrá solo según sea práctica, clasificación o carrera.";
            EngineerAdviceLabel.Text = "Sin recomendación: faltan vueltas de referencia.";
            EngineerSetupLabel.Text = "Sin setup todavía: la fuente no lo ha enviado.";
            UpdateEngineerRows(Array.Empty<CarTelemetry>(), null, EngineerLayout.Neutral);
            return;
        }

        _setupChanges.Observe(snapshot, now);
        var layout = EngineerLayoutSelector.Select(snapshot.Phase);
        _lastEngineerLayout = layout;
        var report = EngineerSectorAnalyzer.Analyze(snapshot);
        var recommendations = EngineerAdvisor.Advise(snapshot, report, _setupChanges);
        var player = snapshot.Cars.FirstOrDefault(car => car.IsPlayer);

        UpdateEngineerRows(snapshot.Cars, report, layout);
        UpdateEngineerCenter(snapshot, report, layout, player);
        EngineerSetupLabel.Text = FormatSetup(snapshot.PlayerSetup, player);
        EngineerLastChangeLabel.Text = _setupChanges.LastChanges.Count == 0
            ? "Último cambio: — (aún no se ha detectado ningún cambio de setup en esta sesión)"
            : $"Último cambio: {string.Join(", ", _setupChanges.LastChanges)}";
        EngineerAdviceLabel.Text = string.Join("\n\n", recommendations.Select(recommendation =>
            $"{recommendation.Title} (confianza {recommendation.Confidence}): {recommendation.Detail}"));

        // Voice: event logic decides, retained data stays silent.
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
            first?.VoiceText,
            player?.IntervalGap?.Value,
            behind?.IntervalGap?.Value), now);
        if (phrase is not null)
            SpeakEngineer(phrase);
    }

    private void UpdateEngineerRows(
        IReadOnlyList<CarTelemetry> cars, EngineerSectorReport? report, EngineerLayout layout)
    {
        var sorted = cars
            .OrderBy(car => car.OverallPosition.HasValue ? 0 : 1)
            .ThenBy(car => car.OverallPosition ?? int.MaxValue)
            .ToArray();
        while (_engineerRows.Count < sorted.Length)
            _engineerRows.Add(new EngineerRowViewModel());
        while (_engineerRows.Count > sorted.Length)
            _engineerRows.RemoveAt(_engineerRows.Count - 1);

        var cut = report?.EliminationCutPosition;
        for (var index = 0; index < sorted.Length; index++)
        {
            var car = sorted[index];
            var row = _engineerRows[index];
            row.Position = car.OverallPosition?.ToString(CultureInfo.InvariantCulture) ?? "—";
            row.RaceNumber = car.RaceNumber?.ToString(CultureInfo.InvariantCulture) ?? "—";
            row.Driver = car.Driver.DisplayName + (car.IsPlayer ? " · TÚ" : string.Empty);
            row.IsPlayer = car.IsPlayer;
            row.TeamBrush = GetTeamBarBrush(car);
            row.ShowCutLine = cut is int cutPosition &&
                              car.OverallPosition == cutPosition + 1;
            if (layout == EngineerLayout.Race)
            {
                row.Main = FormatLeaderGap(car);
                row.Secondary = car.OverallPosition == 1 ? "—" : FormatGapValue(car.IntervalGap);
            }
            else
            {
                row.Main = FormatLapTime(car.BestLap);
                row.Secondary = car.OverallPosition == 1 ? "—" : FormatLeaderGap(car);
            }

            row.Sector1 = FormatSector(car.BestSector1Time);
            row.Sector2 = FormatSector(car.BestSector2Time);
            row.Sector3 = FormatSector(car.BestSector3Time);
            if (report is not null)
            {
                row.Sector1Brush = SectorBrush(EngineerSectorAnalyzer.ColourFor(car, 1, report));
                row.Sector2Brush = SectorBrush(EngineerSectorAnalyzer.ColourFor(car, 2, report));
                row.Sector3Brush = SectorBrush(EngineerSectorAnalyzer.ColourFor(car, 3, report));
            }
        }
    }

    private void UpdateEngineerCenter(
        SessionSnapshot snapshot,
        EngineerSectorReport report,
        EngineerLayout layout,
        CarTelemetry? player)
    {
        var detail = snapshot.SessionDetail;
        EngineerTowerTitle.Text = layout switch
        {
            EngineerLayout.Qualifying => $"TORRE · CLASIFICACIÓN{(detail is null ? string.Empty : $" {detail}")}",
            EngineerLayout.Race => "TORRE · CARRERA",
            EngineerLayout.Practice => $"TORRE · PRÁCTICA{(detail is null ? string.Empty : $" · {detail}")}",
            _ => "TORRE · INGENIERO"
        };
        EngineerTowerNote.Text = report.EliminationCutPosition is int cut
            ? $"corte P{cut} (línea roja)"
            : string.Empty;
        EngineerColMainHeader.Text = layout == EngineerLayout.Race ? "Gap líder" : "Mejor";
        EngineerColSecondaryHeader.Text = layout == EngineerLayout.Race ? "Intervalo" : "Gap pole";
        EngineerTowerFooter.Text =
            $"{snapshot.Cars.Count} pilotos · sectores: morado = mejor de la sesión, verde = tu mejor, amarillo = resto";
        EngineerCenterTitle.Text = layout switch
        {
            EngineerLayout.Qualifying => "ANÁLISIS DE SECTORES · TU VUELTA",
            EngineerLayout.Race => "TU CARRERA",
            EngineerLayout.Practice => "PRÁCTICA · TANDAS Y SECTORES",
            _ => "INGENIERO"
        };

        var timeLabels = new[] { EngineerSector1Time, EngineerSector2Time, EngineerSector3Time };
        var noteLabels = new[] { EngineerSector1Note, EngineerSector2Note, EngineerSector3Note };
        var bars = new[] { EngineerDeltaBar1, EngineerDeltaBar2, EngineerDeltaBar3 };
        var deltaLabels = new[] { EngineerDeltaLabel1, EngineerDeltaLabel2, EngineerDeltaLabel3 };
        var maxDelta = report.Sectors
            .Select(sector => sector.DeltaToAbsoluteBest?.TotalSeconds ?? 0)
            .DefaultIfEmpty(0.5)
            .Max();
        for (var index = 0; index < 3; index++)
        {
            var sector = report.Sectors[index];
            timeLabels[index].Text = FormatSector(sector.PlayerBest);
            timeLabels[index].Foreground = sector.IsWeakest
                ? YellowBrush
                : sector.IsStrongest ? GreenBrush : Brushes.White;
            noteLabels[index].Text = sector.PlayerBest is null
                ? "sin datos: completa una vuelta"
                : $"{(sector.PlayerRank is int rank ? $"P{rank} en el sector" : "sin ranking")}" +
                  (sector.IsStrongest ? " · tu sector fuerte" : string.Empty) +
                  (sector.IsWeakest ? " · tu sector débil" : string.Empty) +
                  (sector.AbsoluteBest is not null
                      ? $"\nmejor del sector {FormatSector(sector.AbsoluteBest)}"
                      : string.Empty);
            var delta = sector.DeltaToAbsoluteBest?.TotalSeconds;
            deltaLabels[index].Text = delta is double value
                ? $"+{value.ToString("0.000", CultureInfo.InvariantCulture)}"
                : "—";
            var width = delta is double deltaValue && maxDelta > 0
                ? Math.Clamp(deltaValue / maxDelta, 0, 1) * 260
                : 0;
            bars[index].Width = width;
            bars[index].Background = delta is double d && d >= 0.150 ? RedBrush : GreenBrush;
        }

        EngineerTheoreticalLabel.Text =
            $"Vuelta teórica {FormatLapTime(report.TheoreticalBestLap)} · " +
            $"Tu mejor {FormatLapTime(report.PlayerBestLap)} · " +
            $"{(layout == EngineerLayout.Race ? "Mejor de carrera" : "Pole")} {FormatLapTime(report.SessionBestLap)}";
        EngineerDetailLabel.Text = layout switch
        {
            EngineerLayout.Race => RaceDetail(snapshot, player),
            EngineerLayout.Practice => PracticeDetail(snapshot, player),
            EngineerLayout.Qualifying => QualifyingDetail(snapshot, report, player),
            _ => "Sesión sin tipo claro: torre y setup con los datos disponibles; " +
                 "en cuanto la fuente declare práctica, clasificación o carrera, el diseño cambiará solo."
        };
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
                  (player?.TyreAgeLaps is int age ? $" · {age} vueltas" : string.Empty));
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
            (player.TyreAgeLaps is int age ? $" · {age} vueltas" : string.Empty) +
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
            (player?.TyreAgeLaps is int age ? $" · {age} vueltas" : string.Empty) +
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

    private static string FormatSetup(CarSetup? setup, CarTelemetry? player)
    {
        if (setup is null)
        {
            return "Sin setup todavía: la fuente no lo ha enviado " +
                   "(en F1 llega con el paquete Car Setups; en otros simuladores puede no existir).";
        }

        string Num(double value, string format) =>
            value.ToString(format, CultureInfo.InvariantCulture);
        var psi = setup.TyrePressuresPsi;
        return string.Join("\n", new[]
        {
            "AERODINÁMICA",
            $"  Alerón delantero {setup.FrontWing} · trasero {setup.RearWing}" +
            (setup.NextFrontWing is double next ? $" · próximo en parada {Num(next, "0")}" : string.Empty),
            "DIFERENCIAL",
            $"  Con gas {setup.DifferentialOnThrottlePercent}% · sin gas {setup.DifferentialOffThrottlePercent}%",
            "GEOMETRÍA",
            $"  Caída del. {Num(setup.FrontCamberDegrees, "0.00")}° · tras. {Num(setup.RearCamberDegrees, "0.00")}°",
            $"  Convergencia del. {Num(setup.FrontToeDegrees, "0.00")}° · tras. {Num(setup.RearToeDegrees, "0.00")}°",
            "SUSPENSIÓN",
            $"  Dureza del. {setup.FrontSuspension} · tras. {setup.RearSuspension}",
            $"  Barras estabilizadoras {setup.FrontAntiRollBar} / {setup.RearAntiRollBar}",
            $"  Altura del. {setup.FrontRideHeight} · tras. {setup.RearRideHeight}",
            "FRENOS",
            $"  Presión {setup.BrakePressurePercent}% · reparto {setup.BrakeBiasPercent}%" +
            (player?.FrontBrakeBiasPercent is int liveBias && liveBias != setup.BrakeBiasPercent
                ? $" (ahora {liveBias}%)"
                : string.Empty) +
            (setup.EngineBrakingPercent is int engine ? $" · freno motor {engine}%" : " · freno motor —"),
            "PRESIONES NEUMÁTICOS (psi)",
            psi.Count == 4
                ? $"  DI {Num(psi[0], "0.0")} · DD {Num(psi[1], "0.0")} · TI {Num(psi[2], "0.0")} · TD {Num(psi[3], "0.0")}"
                : "  —",
            $"COMBUSTIBLE  {Num(setup.FuelLoadKg, "0.0")} kg" +
            (player?.FuelInTankKg is double tank ? $" · en depósito {Num(tank, "0.0")} kg" : string.Empty)
        });
    }
}
