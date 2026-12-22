using System;
using System.IO;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Threading;

namespace TReS.App;

/// <summary>
/// Arranque con registro en %LOCALAPPDATA%\T-ReS-MS\logs\startup.log.
/// Si algo falla al abrir (recurso XAML ausente, sidecar, ajustes),
/// el error queda en el log y se muestra en pantalla con la ruta,
/// en vez de que la app simplemente no abra sin decir nada.
/// </summary>
public partial class App : Application
{
    internal static string LogDirectory => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "T-ReS-MS", "logs");

    internal static string LogPath => Path.Combine(LogDirectory, "startup.log");

    internal static void Log(string message)
    {
        try
        {
            Directory.CreateDirectory(LogDirectory);
            if (File.Exists(LogPath) && new FileInfo(LogPath).Length > 1_000_000)
                File.Delete(LogPath);
            File.AppendAllText(LogPath,
                $"{DateTimeOffset.Now:yyyy-MM-dd HH:mm:ss.fff zzz} {message}{Environment.NewLine}");
        }
        catch
        {
            // El log nunca debe tumbar la app.
        }
    }

    protected override void OnStartup(StartupEventArgs e)
    {
        Log($"Arranque T-ReS MS 0.3.0 · args: {string.Join(' ', e.Args)}");
        DispatcherUnhandledException += OnDispatcherUnhandledException;
        AppDomain.CurrentDomain.UnhandledException += (_, args) =>
            Log($"Excepción no controlada (AppDomain): {args.ExceptionObject}");
        TaskScheduler.UnobservedTaskException += (_, args) =>
        {
            Log($"Excepción en tarea no observada: {args.Exception}");
            args.SetObserved();
        };
        try
        {
            base.OnStartup(e);
            Log("Ventana principal creada.");
        }
        catch (Exception ex)
        {
            Log($"Fallo de arranque: {ex}");
            ShowStartupError(ex);
            Shutdown(1);
        }
    }

    private void OnDispatcherUnhandledException(
        object sender, DispatcherUnhandledExceptionEventArgs e)
    {
        Log($"Excepción no controlada (UI): {e.Exception}");
        var mainWindowVisible = MainWindow is { IsVisible: true };
        e.Handled = true;
        ShowStartupError(e.Exception);
        if (!mainWindowVisible)
            Shutdown(1);
    }

    private static void ShowStartupError(Exception ex)
    {
        try
        {
            MessageBox.Show(
                $"T-ReS MS ha encontrado un error{(Current?.MainWindow is { IsVisible: true } ? "" : " al abrir")}:\n\n" +
                $"{ex.GetType().Name}: {ex.Message}\n\n" +
                $"Detalle guardado en:\n{LogPath}",
                "T-ReS MS",
                MessageBoxButton.OK,
                MessageBoxImage.Error);
        }
        catch
        {
            // Sin UI disponible, el log ya tiene el detalle.
        }
    }
}
