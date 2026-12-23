using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace TReS.App;

/// <summary>
/// Read-only LMU-Socket installation check for the AJUSTES assistant.
/// It never writes inside the game folder: it reports what is missing and
/// the exact CustomPluginVariables.JSON snippet for Ivan to paste/confirm.
/// </summary>
public static class LmuPluginCheck
{
    public const string RecommendedSnippet =
        "\"LeMansUltimateTelemetryPlugin.dll\": { \"Enabled\": 1, \"scoring\": 1, \"telemetry\": 2, \"debug\": 0 }";

    public static string Run()
    {
        var roots = SteamLibraries()
            .Select(lib => Path.Combine(lib, "steamapps", "common", "Le Mans Ultimate"))
            .Where(Directory.Exists).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        if (roots.Count == 0)
            return "LMU no encontrado en las bibliotecas de Steam conocidas. " +
                   "Instala LMU-Socket 0.2.2: DLL en <LMU>\\Plugins y configura " +
                   "UserData\\player\\CustomPluginVariables.JSON con: " + RecommendedSnippet;
        var lines = new List<string>();
        foreach (var root in roots)
        {
            var dll = Path.Combine(root, "Plugins", "LeMansUltimateTelemetryPlugin.dll");
            lines.Add(File.Exists(dll)
                ? $"✓ Plugin presente: {dll}"
                : $"✗ Falta el plugin: copia LeMansUltimateTelemetryPlugin.dll (LMU-Socket 0.2.2) a {Path.Combine(root, "Plugins")}");
            var cfg = Path.Combine(root, "UserData", "player", "CustomPluginVariables.JSON");
            if (!File.Exists(cfg))
            {
                lines.Add($"✗ Falta {cfg}: créalo con {{ {RecommendedSnippet} }} y reinicia LMU.");
                continue;
            }
            try
            {
                using var doc = JsonDocument.Parse(File.ReadAllText(cfg));
                if (!doc.RootElement.TryGetProperty("LeMansUltimateTelemetryPlugin.dll", out var entry))
                {
                    lines.Add($"✗ CustomPluginVariables.JSON sin entrada del plugin: añade {RecommendedSnippet} y reinicia LMU.");
                    continue;
                }
                int Get(string name) => entry.TryGetProperty(name, out var v) &&
                    v.ValueKind == JsonValueKind.Number && v.TryGetInt32(out var n) ? n : -1;
                lines.Add(Get("Enabled") == 1 ? "✓ Enabled=1" : "✗ Enabled debe ser 1");
                lines.Add(Get("scoring") == 1 ? "✓ scoring=1 (sesión y parrilla)"
                    : "✗ scoring debe ser 1: sin él no llegan sesión ni parrilla");
                lines.Add(Get("telemetry") >= 1 ? $"✓ telemetry={Get("telemetry")}"
                    : "• telemetry=0: vale para clasificación/mapa; 2 da telemetría de todos los coches");
                lines.Add(Get("debug") == 1
                    ? "• debug=1: log en UserData\\Log\\LeMansUltimatePluginLog.txt"
                    : "• debug=0 (pon 1 solo para diagnosticar)");
            }
            catch (Exception ex) when (ex is JsonException or IOException)
            {
                lines.Add($"✗ No se pudo leer CustomPluginVariables.JSON: {ex.Message}");
            }
        }
        lines.Add("T-ReS escucha UDP 5000. Tras cambiar la config, reinicia LMU con T-ReS abierto. " +
                  "Esta comprobación no modifica el juego.");
        return string.Join("\n", lines);
    }

    private static IEnumerable<string> SteamLibraries()
    {
        var candidates = new List<string>
        {
            @"C:\Program Files (x86)\Steam", @"C:\Program Files\Steam"
        };
        foreach (var steam in candidates.Where(Directory.Exists))
        {
            yield return steam;
            var vdf = Path.Combine(steam, "steamapps", "libraryfolders.vdf");
            if (!File.Exists(vdf))
                continue;
            string text;
            try { text = File.ReadAllText(vdf); }
            catch (IOException) { continue; }
            foreach (Match match in Regex.Matches(text, "\"path\"\\s+\"([^\"]+)\""))
                yield return match.Groups[1].Value.Replace(@"\\", @"\");
        }
    }
}
