using System;
using System.IO;
using System.Text.Json;
using System.Text.Json.Nodes;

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
    public int CspPort { get; init; } = 20778;
    public string? PreferredSimulator { get; init; }

    /// <summary>Engineer mode on the TIMING tab. Off by default: Ivan opts in.</summary>
    public bool EngineerEnabled { get; init; }

    /// <summary>Engineer voice (local Windows TTS). Off by default so it never surprises.</summary>
    public bool EngineerVoiceEnabled { get; init; }

    /// <summary>SAPI voice rate, -10..10.</summary>
    public int EngineerVoiceRate { get; init; }

    /// <summary>SAPI voice volume, 0..100.</summary>
    public int EngineerVoiceVolume { get; init; } = 100;

    /// <summary>History retention: keep at most this many sessions (favorites protected).</summary>
    public int HistoryMaxSessions { get; init; } = 20;

    /// <summary>History retention: keep at most this many megabytes of sessions.</summary>
    public int HistoryMaxMegabytes { get; init; } = 2048;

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
            var loaded = JsonSerializer.Deserialize<TelemetryAppSettings>(
                File.ReadAllText(SettingsPath), JsonOptions) ?? new TelemetryAppSettings();
            return loaded.Sanitize(out error);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            error = ex.Message;
            return new TelemetryAppSettings();
        }
    }

    private TelemetryAppSettings Sanitize(out string? warning)
    {
        var warnings = new System.Collections.Generic.List<string>();
        var lmuPort = ValidPort(LmuPort, 5000, "lmuPort", warnings);
        var accPort = ValidPort(AccPort, 9000, "accPort", warnings);
        var f1Port = ValidPort(F1Port, 20777, "f1Port", warnings);
        var cspPort = ValidPort(CspPort, 20778, "cspPort", warnings);
        var accHost = string.IsNullOrWhiteSpace(AccHost) ? "127.0.0.1" : AccHost.Trim();
        if (string.IsNullOrWhiteSpace(AccHost))
            warnings.Add("accHost vacío; se usa 127.0.0.1.");
        var interval = AccRealtimeIntervalMilliseconds;
        if (interval is < 20 or > 2000)
        {
            warnings.Add("accRealtimeIntervalMilliseconds fuera de 20-2000; se usa 100.");
            interval = 100;
        }

        var ac1Path = NormalizeOptionalPath(Ac1SnapshotPath, "ac1SnapshotPath", warnings);
        var evoLogPath = NormalizeOptionalPath(EvoServerLogPath, "evoServerLogPath", warnings);
        var preferred = PreferredSimulator?.Trim().ToLowerInvariant();
        if (!string.IsNullOrWhiteSpace(preferred) &&
            preferred is not ("lmu" or "acc" or "f1" or "assetto_corsa_2014" or "assetto_corsa_evo" or "rf2" or "ams2"))
        {
            warnings.Add($"preferredSimulator '{preferred}' no reconocido; se ignora.");
            preferred = null;
        }

        warning = warnings.Count == 0 ? null : string.Join(" ", warnings);
        return new TelemetryAppSettings
        {
            LmuPort = lmuPort,
            AccHost = accHost,
            AccPort = accPort,
            AccDisplayName = string.IsNullOrWhiteSpace(AccDisplayName) ? "T-ReS Multi-Sim" : AccDisplayName.Trim(),
            AccConnectionPassword = AccConnectionPassword ?? string.Empty,
            AccCommandPassword = AccCommandPassword ?? string.Empty,
            AccRealtimeIntervalMilliseconds = interval,
            F1Port = f1Port,
            Ac1SnapshotPath = ac1Path,
            EvoServerLogPath = evoLogPath,
            CspPort = cspPort,
            PreferredSimulator = preferred,
            EngineerEnabled = EngineerEnabled,
            EngineerVoiceEnabled = EngineerVoiceEnabled,
            EngineerVoiceRate = Math.Clamp(EngineerVoiceRate, -10, 10),
            EngineerVoiceVolume = Math.Clamp(EngineerVoiceVolume, 0, 100),
            HistoryMaxSessions = Math.Clamp(HistoryMaxSessions, 1, 1000),
            HistoryMaxMegabytes = Math.Clamp(HistoryMaxMegabytes, 16, 102400)
        };
    }

    /// <summary>
    /// Persists only the engineer preferences into settings.json, preserving
    /// every other key (ports, paths, passwords) exactly as Ivan left it.
    /// Creates the file/folder when missing. Failures are reported, never
    /// thrown into the UI.
    /// </summary>
    public static string? SaveEngineerPreferences(
        bool engineerEnabled, bool voiceEnabled, int voiceRate, int voiceVolume)
    {
        try
        {
            JsonObject root;
            if (File.Exists(SettingsPath))
            {
                root = JsonNode.Parse(File.ReadAllText(SettingsPath),
                    documentOptions: new JsonDocumentOptions
                    {
                        CommentHandling = JsonCommentHandling.Skip
                    }) as JsonObject ?? new JsonObject();
            }
            else
            {
                root = new JsonObject();
            }

            root["engineerEnabled"] = JsonValue.Create(engineerEnabled);
            root["engineerVoiceEnabled"] = JsonValue.Create(voiceEnabled);
            root["engineerVoiceRate"] = JsonValue.Create(Math.Clamp(voiceRate, -10, 10));
            root["engineerVoiceVolume"] = JsonValue.Create(Math.Clamp(voiceVolume, 0, 100));
            Directory.CreateDirectory(Path.GetDirectoryName(SettingsPath)!);
            File.WriteAllText(SettingsPath,
                root.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
            return null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            return ex.Message;
        }
    }

    /// <summary>Persists only the history retention keys, preserving the rest.</summary>
    public static string? SaveHistoryPreferences(int maxSessions, int maxMegabytes)
    {
        try
        {
            JsonObject root;
            if (File.Exists(SettingsPath))
            {
                root = JsonNode.Parse(File.ReadAllText(SettingsPath),
                    documentOptions: new JsonDocumentOptions
                    {
                        CommentHandling = JsonCommentHandling.Skip
                    }) as JsonObject ?? new JsonObject();
            }
            else
            {
                root = new JsonObject();
            }

            root["historyMaxSessions"] = JsonValue.Create(Math.Clamp(maxSessions, 1, 1000));
            root["historyMaxMegabytes"] = JsonValue.Create(Math.Clamp(maxMegabytes, 16, 102400));
            Directory.CreateDirectory(Path.GetDirectoryName(SettingsPath)!);
            File.WriteAllText(SettingsPath,
                root.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
            return null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            return ex.Message;
        }
    }

    private static int ValidPort(int value, int fallback, string name, System.Collections.Generic.List<string> warnings)
    {
        if (value is >= 1 and <= 65535)
            return value;
        warnings.Add($"{name} inválido; se usa {fallback}.");
        return fallback;
    }

    private static string? NormalizeOptionalPath(
        string? value,
        string name,
        System.Collections.Generic.List<string> warnings)
    {
        if (string.IsNullOrWhiteSpace(value))
            return null;
        try
        {
            return Path.GetFullPath(value.Trim());
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            warnings.Add($"{name} no es una ruta válida y se ignora.");
            return null;
        }
    }
}
