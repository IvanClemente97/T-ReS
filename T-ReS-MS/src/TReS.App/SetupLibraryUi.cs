using System.Globalization;
using System.Windows;
using TReS.Domain;

namespace TReS.App;

/// <summary>
/// Biblioteca de setups por juego + circuito (+ layout + tipo de sesión),
/// persistida en el sidecar Node/SQLite del historial (history.db).
/// Al entrar a un circuito conocido el ingeniero comenta una sola vez por
/// sesión cuál es tu mejor setup guardado y en qué difiere del actual;
/// Ivan lo aplica en boxes (la telemetría es solo lectura). El setup
/// actual se guarda solo al completar una vuelta válida, y guardar uno
/// peor nunca pisa el recomendado (lo calcula el sidecar: favorito, o
/// mejor vuelta comparable). Lo sintético nunca se guarda.
/// </summary>
public partial class MainWindow
{
    private string? _savedSetupComment;
    private bool _savedSetupIsFavorite;
    private SavedSetup? _savedSetup;
    private string? _setupLibrarySessionKey;
    private string? _setupLibraryAnnouncedKey;
    private string? _setupLibrarySavedKey;
    private bool _setupLibraryBusy;

    private void RefreshSetupLibraryLabel()
    {
        var hasSaved = _savedSetup is not null;
        SetupLibraryLabel.Text = hasSaved
            ? (_savedSetupIsFavorite ? "★ Favorito · " : string.Empty) + _savedSetupComment
            : _savedSetupComment ?? "Sin setup guardado para este circuito todavía.";
        SetupTrySavedButton.IsEnabled = hasSaved;
        SetupFavoriteButton.IsEnabled = hasSaved;
        SetupDeleteButton.IsEnabled = hasSaved;
        SetupFavoriteButton.Content = _savedSetupIsFavorite ? "Quitar favorito" : "Fijar favorito";
    }

    /// <summary>Called from UpdateEngineer at 4 Hz; does its own throttling.</summary>
    private void ObserveSetupLibrary(SessionSnapshot snapshot, CarTelemetry? player, bool retained)
    {
        if (retained || snapshot.IsSynthetic || _demoSnapshot is not null)
            return;
        var trackId = snapshot.TrackId ?? snapshot.TrackName;
        if (string.IsNullOrWhiteSpace(trackId))
            return;
        var phase = snapshot.Phase.ToString();
        var sessionKey = $"{snapshot.SimulatorId}|{trackId}|{snapshot.TrackLayout}|{phase}|{snapshot.SessionId}";
        if (sessionKey != _setupLibrarySessionKey)
        {
            _setupLibrarySessionKey = sessionKey;
            _savedSetup = null;
            _savedSetupComment = null;
            _savedSetupIsFavorite = false;
            RefreshSetupLibraryLabel();
            _ = LoadSavedSetupAsync(snapshot, trackId, phase, sessionKey);
        }

        if (snapshot.PlayerSetup is { } setup && player?.BestLap is { } bestLap &&
            bestLap > TimeSpan.Zero)
        {
            var saveKey = $"{sessionKey}|{bestLap.TotalSeconds.ToString("0.000", CultureInfo.InvariantCulture)}";
            if (saveKey != _setupLibrarySavedKey && !_setupLibraryBusy)
            {
                _setupLibrarySavedKey = saveKey;
                _ = SaveCurrentSetupAsync(snapshot, player, setup, trackId, phase, sessionKey);
            }
        }
    }

    private async Task LoadSavedSetupAsync(
        SessionSnapshot snapshot, string trackId, string phase, string sessionKey)
    {
        try
        {
            await _historyClient.EnsureStartedAsync();
            var saved = await _historyClient.GetBestSetupAsync(
                snapshot.SimulatorId, trackId, snapshot.TrackLayout, phase);
            if (_setupLibrarySessionKey != sessionKey || _isClosing)
                return;
            _savedSetup = saved;
            _savedSetupIsFavorite = saved?.IsFavorite == true;
            _savedSetupComment = saved is null
                ? $"Sin setup guardado en {snapshot.TrackName ?? trackId} con {SimulatorDisplayName(snapshot.SimulatorId)} todavía: " +
                  "completa una vuelta válida y guardaré el actual como referencia."
                : DescribeSavedSetup(snapshot, saved);
            RefreshSetupLibraryLabel();
            if (saved is not null && _setupLibraryAnnouncedKey != sessionKey)
            {
                _setupLibraryAnnouncedKey = sessionKey;
                var comment = _savedSetupComment!;
                QueueEngineerNote(comment);
                if (_engineerEnabled && _engineerVoiceEnabled)
                    SpeakEngineer(comment);
            }
        }
        catch
        {
            // History unavailable: live telemetry keeps working.
        }
    }

    private async Task SaveCurrentSetupAsync(
        SessionSnapshot snapshot, CarTelemetry player, CarSetup setup,
        string trackId, string phase, string sessionKey)
    {
        _setupLibraryBusy = true;
        try
        {
            await _historyClient.EnsureStartedAsync();
            var saved = new SavedSetup(
                Guid.NewGuid().ToString("N"),
                snapshot.SimulatorId,
                trackId,
                snapshot.TrackLayout,
                phase,
                player.Driver.TeamName,
                DateTimeOffset.UtcNow,
                setup,
                player.BestLap?.TotalSeconds,
                player.BestSector1Time?.TotalSeconds,
                player.BestSector2Time?.TotalSeconds,
                player.BestSector3Time?.TotalSeconds,
                snapshot.WeatherLabel is null
                    ? null
                    : $"{snapshot.WeatherLabel} · pista {snapshot.TrackTemperatureC?.ToString(CultureInfo.InvariantCulture) ?? "—"}°C",
                IsFavorite: false,
                IsRecommended: false);
            if (await _historyClient.SaveSetupAsync(saved) &&
                _setupLibrarySessionKey == sessionKey && !_isClosing)
            {
                await LoadSavedSetupAsync(snapshot, trackId, phase, sessionKey);
            }
        }
        catch
        {
            // Same degradation as the history: never break live telemetry.
        }
        finally
        {
            _setupLibraryBusy = false;
        }
    }

    private string DescribeSavedSetup(SessionSnapshot snapshot, SavedSetup saved)
    {
        var lap = saved.BestLapSeconds is double seconds
            ? $"con él hiciste {FormatLapTime(TimeSpan.FromSeconds(seconds))}"
            : "sin vuelta válida registrada";
        var diff = snapshot.PlayerSetup is { } current
            ? SetupDiffText(current, saved.Setup)
            : "el actual aún no ha llegado";
        var recommended = saved.IsRecommended ? "tu mejor setup guardado" : "tu setup guardado más reciente";
        return $"En {snapshot.TrackName ?? saved.TrackId} con {SimulatorDisplayName(snapshot.SimulatorId)} " +
               $"{recommended} es del {saved.SavedAt.LocalDateTime:dd/MM/yyyy}, {lap}. " +
               (diff.Length == 0
                   ? "Es el mismo que llevas ahora."
                   : $"Difiere del actual en {diff}. Tú lo aplicas en boxes.");
    }

    private static string SetupDiffText(CarSetup current, CarSetup saved)
    {
        var parts = new List<string>();
        void Diff(string label, double now, double then, string format = "0")
        {
            if (Math.Abs(now - then) > 0.0005)
                parts.Add($"{label} {then.ToString(format, CultureInfo.InvariantCulture)} guardado vs " +
                          $"{now.ToString(format, CultureInfo.InvariantCulture)} actual");
        }
        Diff("alerón delantero", current.FrontWing, saved.FrontWing);
        Diff("alerón trasero", current.RearWing, saved.RearWing);
        Diff("diferencial con gas", current.DifferentialOnThrottlePercent, saved.DifferentialOnThrottlePercent);
        Diff("diferencial sin gas", current.DifferentialOffThrottlePercent, saved.DifferentialOffThrottlePercent);
        Diff("caída delantera", current.FrontCamberDegrees, saved.FrontCamberDegrees, "0.00");
        Diff("caída trasera", current.RearCamberDegrees, saved.RearCamberDegrees, "0.00");
        Diff("convergencia delantera", current.FrontToeDegrees, saved.FrontToeDegrees, "0.00");
        Diff("convergencia trasera", current.RearToeDegrees, saved.RearToeDegrees, "0.00");
        Diff("suspensión delantera", current.FrontSuspension, saved.FrontSuspension);
        Diff("suspensión trasera", current.RearSuspension, saved.RearSuspension);
        Diff("barra delantera", current.FrontAntiRollBar, saved.FrontAntiRollBar);
        Diff("barra trasera", current.RearAntiRollBar, saved.RearAntiRollBar);
        Diff("altura delantera", current.FrontRideHeight, saved.FrontRideHeight);
        Diff("altura trasera", current.RearRideHeight, saved.RearRideHeight);
        Diff("presión de freno", current.BrakePressurePercent, saved.BrakePressurePercent);
        Diff("reparto de freno", current.BrakeBiasPercent, saved.BrakeBiasPercent);
        return string.Join(", ", parts.Take(6)) +
               (parts.Count > 6 ? $" y {parts.Count - 6} más" : string.Empty);
    }

    private void OnSetupTrySavedClicked(object sender, RoutedEventArgs e)
    {
        if (_lastEngineerSnapshot is null || _savedSetup is null)
            return;
        _setupChanges.MarkReference(
            _lastEngineerSnapshot, DateTimeOffset.UtcNow, _lastEngineerSignals);
        _savedSetupComment += "\n✓ Registrado: aplica el setup guardado en boxes y compararé el resultado.";
        RefreshSetupLibraryLabel();
    }

    private async void OnSetupFavoriteClicked(object sender, RoutedEventArgs e)
    {
        if (_savedSetup is null)
            return;
        var target = !_savedSetupIsFavorite;
        if (await _historyClient.SetSetupFavoriteAsync(_savedSetup.Id, target))
        {
            _savedSetupIsFavorite = target;
            _savedSetup = _savedSetup with { IsFavorite = target };
            RefreshSetupLibraryLabel();
        }
    }

    private async void OnSetupDeleteClicked(object sender, RoutedEventArgs e)
    {
        if (_savedSetup is null)
            return;
        var confirm = MessageBox.Show(
            "¿Borrar el setup guardado de este circuito? El historial de sesiones no se toca.",
            "T-ReS MS", MessageBoxButton.YesNo, MessageBoxImage.Question);
        if (confirm != MessageBoxResult.Yes)
            return;
        if (await _historyClient.DeleteSetupAsync(_savedSetup.Id))
        {
            _savedSetup = null;
            _savedSetupIsFavorite = false;
            _savedSetupComment = "Setup guardado borrado. Completa una vuelta válida y guardaré el actual.";
            _setupLibrarySavedKey = null;
            RefreshSetupLibraryLabel();
        }
    }
}
