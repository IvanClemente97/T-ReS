using System;
using System.Collections.Generic;
using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using TReS.Domain;
using TReS.TrackData;

namespace TReS.App;

/// <summary>
/// Screenshot mode for CI / visual review:
///   TReS-MS.exe --screenshot &lt;ruta.png&gt; [--tab timing|mapa|telemetria|estrategia|historial|setup|sesion|ajustes]
///   (--tab setup alone captures the setup sheet with the engineer off;
///   add --engineer quali|race|practice for the recommendations)
///   [--engineer quali|race|practice] [--size 1366x768]  (engineer layout / session phase;
///   combine with --tab telemetria|estrategia to review the shared tower)
/// Starts the window with a synthetic demo snapshot (Melbourne, clearly
/// badged "DATOS DE EJEMPLO · CAPTURA" in the top bar), renders it to PNG
/// with <see cref="RenderTargetBitmap"/> once layout has settled, and exits
/// (0 on success, 1 on failure). Adapters are never started, no ports are
/// opened and no learned outline is persisted. A normal start (no
/// --screenshot) never sees any of this data.
/// </summary>
public partial class MainWindow
{
    private static (string? Path, string? Tab, string? Engineer, (double Width, double Height)? Size) ParseScreenshotArgs(string[] args)
    {
        string? path = null;
        string? tab = null;
        string? engineer = null;
        (double Width, double Height)? size = null;
        for (var index = 0; index < args.Length - 1; index++)
        {
            if (string.Equals(args[index], "--screenshot", StringComparison.OrdinalIgnoreCase))
                path = args[index + 1];
            else if (string.Equals(args[index], "--tab", StringComparison.OrdinalIgnoreCase))
                tab = args[index + 1].ToLowerInvariant();
            else if (string.Equals(args[index], "--engineer", StringComparison.OrdinalIgnoreCase))
                engineer = args[index + 1].ToLowerInvariant();
            else if (string.Equals(args[index], "--size", StringComparison.OrdinalIgnoreCase))
            {
                var parts = args[index + 1].ToLowerInvariant().Split('x');
                if (parts.Length == 2
                    && double.TryParse(parts[0], out var width)
                    && double.TryParse(parts[1], out var height)
                    && width >= 800 && height >= 500)
                    size = (width, height);
            }
        }

        if (tab is not ("timing" or "mapa" or "telemetria" or "estrategia" or "historial" or "setup" or "sesion" or "ajustes"))
            tab = null;
        if (engineer is not ("quali" or "race" or "practice"))
            engineer = null;
        return (string.IsNullOrWhiteSpace(path) ? null : path, tab, engineer, size);
    }

    private void CaptureScreenshotAndExit()
    {
        try
        {
            // Force a full refresh at the final size so the map, tower and
            // pace chart are all drawn for the captured dimensions.
            _lastClassificationRefreshUtc = DateTimeOffset.MinValue;
            _paceSignature = null;
            UpdateLayout();
            RefreshDashboard();
            UpdateLayout();
            DrawPace(_lastPaceHistory);

            var width = (int)Math.Ceiling(RootGrid.ActualWidth);
            var height = (int)Math.Ceiling(RootGrid.ActualHeight);
            if (width <= 0 || height <= 0)
                throw new InvalidOperationException("la ventana no tiene tamaño para capturar");

            var bitmap = new RenderTargetBitmap(width, height, 96, 96, PixelFormats.Pbgra32);
            bitmap.Render(RootGrid);

            var fullPath = Path.GetFullPath(_screenshotPath!);
            var directory = Path.GetDirectoryName(fullPath);
            if (!string.IsNullOrEmpty(directory))
                Directory.CreateDirectory(directory);

            var encoder = new PngBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(bitmap));
            using (var stream = File.Create(fullPath))
                encoder.Save(stream);

            Application.Current.Shutdown(0);
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"--screenshot: {ex.Message}");
            Application.Current.Shutdown(1);
        }
    }

    private void FillDemoAdapterRows()
    {
        if (_adapterRows.Count > 0)
            return;

        (string Short, string Name, string State, string ShortState, Brush Dot)[] demo =
        {
            ("LMU", "Le Mans Ultimate", "Conectado / escuchando", "esperando", WaitingBrush),
            ("ACC", "Assetto Corsa Competizione", "Conectado / escuchando", "esperando", WaitingBrush),
            ("F1", "F1 (datos de ejemplo)", "En vivo", "en vivo", ConnectedBrush),
            ("AC1", "Assetto Corsa (puente JSON)", "Desconectado", "esperando", GreyBrush),
            ("EVO", "Assetto Corsa EVO", "Conectado / escuchando", "esperando", WaitingBrush)
        };
        foreach (var item in demo)
        {
            _adapterRows.Add(new AdapterStatusRowViewModel
            {
                ShortName = item.Short,
                DisplayName = item.Name,
                State = item.State,
                StateShort = item.ShortState,
                DotBrush = item.Dot,
                Traffic = "captura con datos de ejemplo",
                LastSample = "—",
                Detail = "Modo captura: adaptadores no arrancados."
            });
        }
    }

    /// <summary>Synthetic closed loop, roughly Melbourne-shaped; demo only.</summary>
    private static (double X, double Z) DemoTrackPoint(double progress)
    {
        var angle = progress * Math.PI * 2;
        var radius = 1050 + 260 * Math.Sin(2 * angle + 0.6) + 140 * Math.Sin(5 * angle);
        return (radius * Math.Cos(angle), radius * Math.Sin(angle) * 0.72);
    }

    private SessionSnapshot BuildDemoSnapshot()
    {
        // Pre-feed the outline recorder with one full demo lap so the map
        // shows a closed learned outline. JustClosed happens here, before
        // the first render, so nothing is ever saved to the tracks folder.
        var identity = new TrackIdentity("f1", "demo-melbourne", null, "Melbourne (ejemplo)");
        const string playerParticipant = "demo-car-12";
        for (var step = 0; step < 720; step++)
        {
            var progress = step / 720.0;
            var point = DemoTrackPoint(progress);
            _outlineRecorder.Observe(
                identity, playerParticipant,
                new TrackCoordinate(point.X, point.Z), progress, completedLaps: 13);
        }

        var wrap = DemoTrackPoint(0.002);
        _outlineRecorder.Observe(
            identity, playerParticipant,
            new TrackCoordinate(wrap.X, wrap.Z), 0.002, completedLaps: 14);

        (string Name, string Team, string Color, int Number)[] field =
        {
            ("M. Vidal", "Apex Racing", "#3671C6", 1),
            ("J. Kovač", "Apex Racing", "#3671C6", 11),
            ("L. Ferrer", "Scuderia Rossa", "#E80020", 16),
            ("C. Dubois", "Scuderia Rossa", "#E80020", 55),
            ("G. Santos", "Papaya GP", "#FF8000", 4),
            ("O. Lindqvist", "Papaya GP", "#FF8000", 81),
            ("F. Romano", "Silver Arrows", "#27F4D2", 63),
            ("K. Tanaka", "Silver Arrows", "#27F4D2", 12),
            ("A. Novak", "Verde Corse", "#229971", 14),
            ("P. Moreau", "Verde Corse", "#229971", 18),
            ("D. Okafor", "Azul F1 Team", "#64C4FF", 23),
            ("I. Clemente", "Azul F1 Team", "#64C4FF", 97),
            ("R. Petrov", "Blanco GP", "#B6BABD", 27),
            ("H. Müller", "Blanco GP", "#B6BABD", 30),
            ("T. Nguyen", "Rosa Racing", "#FF87BC", 10),
            ("S. Haddad", "Rosa Racing", "#FF87BC", 22),
            ("E. Johansson", "Naranja Mecánica", "#FF6B35", 31),
            ("V. Sokolov", "Naranja Mecánica", "#FF6B35", 87),
            ("B. Carter", "Gris Motorsport", "#6692FF", 3),
            ("N. Adeyemi", "Gris Motorsport", "#6692FF", 43)
        };
        double[] intervals =
            { 0, 1.842, 0.967, 2.415, 1.203, 0.654, 3.118, 1.477, 0.892, 2.036,
              1.664, 0.781, 2.529, 1.091, 3.402, 0.518, 1.935, 2.764, 1.346, 4.021 };
        string[] compounds = { "Medio", "Medio", "Blando", "Medio", "Duro" };

        var cars = new List<CarTelemetry>();
        var cumulativeGap = 0.0;
        for (var index = 0; index < field.Length; index++)
        {
            var position = index + 1;
            cumulativeGap += intervals[index];
            var isPlayer = position == 12;
            var progress = 0.63 - cumulativeGap * 0.006;
            if (progress < 0)
                progress += 1;
            var point = DemoTrackPoint(progress);
            var lastLap = TimeSpan.FromSeconds(80.9 + index * 0.21 + (index % 3) * 0.17);
            var bestLap = isPlayer
                ? TimeSpan.FromSeconds(80.512)
                : TimeSpan.FromSeconds(79.8 + index * 0.16);

            cars.Add(new CarTelemetry(
                new DriverIdentity(
                    $"demo-driver-{position}", field[index].Name, null, null,
                    field[index].Team, "F1"),
                position,
                null,
                13,
                isPlayer ? TimeSpan.FromSeconds(80.512) : lastLap,
                bestLap,
                position == 1 ? null : TimeSpan.FromSeconds(cumulativeGap),
                point.X,
                0,
                point.Z,
                field[index].Color)
            {
                ParticipantId = $"demo-car-{position}",
                RaceNumber = field[index].Number,
                IsPlayer = isPlayer,
                LastUpdatedAt = DateTimeOffset.UtcNow,
                Position = new TelemetryPosition(
                    PositionKind.TrackProgress, null, null, null, progress, null, "demo"),
                WorldPosition = new TelemetryPosition(
                    PositionKind.World3D, point.X, 0, point.Z, null, DistanceUnit.Meter, "demo"),
                LapProgress = progress,
                LeaderGap = position == 1
                    ? null
                    : new GapMeasurement(cumulativeGap, GapKind.TimeToLeader, GapUnit.Seconds),
                IntervalGap = position == 1
                    ? null
                    : new GapMeasurement(intervals[index], GapKind.TimeToCarAhead, GapUnit.Seconds),
                CurrentSector = 1 + index % 3,
                BestSector1Time = TimeSpan.FromSeconds(27.102 + index * 0.055),
                BestSector2Time = TimeSpan.FromSeconds(25.579 + index * 0.062),
                BestSector3Time = TimeSpan.FromSeconds(27.616 + index * 0.048),
                PitStops = index % 2,
                FuelInTankKg = isPlayer ? 42.5 : null,
                FuelRemainingLaps = isPlayer ? 24.5 : null,
                FrontBrakeBiasPercent = isPlayer ? 56 : null,
                TyreCompound = compounds[index % compounds.Length],
                TyreAgeLaps = 6 + index % 14,
                // Full player-car detail only on the player's car, as a real
                // source would provide it.
                Sector1Time = isPlayer ? TimeSpan.FromSeconds(27.412) : null,
                Sector2Time = isPlayer ? TimeSpan.FromSeconds(31.205) : null,
                SpeedKmh = isPlayer ? 287 : null,
                Throttle = isPlayer ? 0.92 : null,
                Brake = isPlayer ? 0.0 : null,
                Gear = isPlayer ? 7 : null,
                DrsActive = isPlayer ? true : null,
                TyrePressuresBar = isPlayer
                    ? new[] { 1.42, 1.43, 1.31, 1.32 }
                    : null
            });
            if (isPlayer)
            {
                // Player is on mediums, 12 laps old, currently in sector 3.
                cars[^1] = cars[^1] with
                {
                    CurrentSector = 3,
                    TyreCompound = "Medio",
                    TyreAgeLaps = 12,
                    BestSector1Time = TimeSpan.FromSeconds(27.214),
                    BestSector2Time = TimeSpan.FromSeconds(25.891),
                    BestSector3Time = TimeSpan.FromSeconds(27.877)
                };
            }
        }

        var engineerPhase = _screenshotEngineer switch
        {
            "quali" => SessionPhase.Qualifying,
            "practice" => SessionPhase.Practice,
            _ => SessionPhase.Race
        };
        return new SessionSnapshot(
            "f1", "Melbourne (ejemplo)", null, DateTimeOffset.UtcNow, cars)
        {
            TrackId = "demo-melbourne",
            Phase = engineerPhase,
            SessionDetail = _screenshotEngineer switch
            {
                "quali" => "Q2",
                "practice" => "Práctica 2",
                _ => "Carrera"
            },
            PlayerSetup = new CarSetup(
                32, 28, 55, 45, -3.40, -1.90, 0.05, 0.15,
                35, 12, 8, 6, 22, 38, 98, 56, 70,
                new double[] { 23.5, 23.5, 21.0, 21.0 }, 0, 12.5)
            {
                NextFrontWing = 33
            },
            TotalLaps = 57,
            SessionElapsed = TimeSpan.FromMinutes(38) + TimeSpan.FromSeconds(24),
            SessionTimeRemaining = TimeSpan.FromMinutes(52) + TimeSpan.FromSeconds(10),
            WeatherLabel = "Despejado",
            TrackTemperatureC = 31,
            AirTemperatureC = 24,
            FlagLabel = "Bandera verde",
            PlayerLapHistory = new[]
            {
                TimeSpan.FromSeconds(81.240),
                TimeSpan.FromSeconds(80.980),
                TimeSpan.FromSeconds(81.105),
                TimeSpan.FromSeconds(80.764),
                TimeSpan.FromSeconds(80.512)
            }
        };
    }
}
