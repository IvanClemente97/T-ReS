using System;
using System.IO;
using System.Text.Json;

namespace TReS.App;

public sealed class TelemetryAppSettings
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = true,
        ReadCommentHandling = JsonCommentHandling.Skip
    };

    public int LmuPort { get; init; } = 5000;
    public string AccHost { get; init; } = "127.0.0.1";
    public int AccPort { get; init; } = 9000;
    public string AccDisplayName { get; init; } = "T-ReS Multi-Sim";
    public string AccConnectionPassword { get; init; } = "";
    public string AccCommandPassword { get; init; } = "";
    public int AccRealtimeIntervalMilliseconds { get; init; } = 100;
    public int F1Port { get; init; } = 20777;
    public string? Ac1SnapshotPath { get; init; }
    public string? EvoServerLogPath { get; init; }
    public string? PreferredSimulator { get; init; }

    public static string SettingsPath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "T-ReS-MS",
        "settings.json");

    public static TelemetryAppSettings Load(out string? error)
    {
        error = null;
        if (!File.Exists(SettingsPath))
            return new TelemetryAppSettings();

        try
        {
            return JsonSerializer.Deserialize<TelemetryAppSettings>(
                File.ReadAllText(SettingsPath), JsonOptions) ?? new TelemetryAppSettings();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            error = ex.Message;
            return new TelemetryAppSettings();
        }
    }
}
