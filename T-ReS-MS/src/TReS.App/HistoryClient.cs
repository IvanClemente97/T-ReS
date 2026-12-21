using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace TReS.App;

/// <summary>One saved session as listed in the HISTORIAL tab.</summary>
public sealed record HistorySessionSummary(
    string Id,
    string Simulator,
    string? Track,
    string? Layout,
    string? SessionType,
    string? Detail,
    DateTimeOffset StartedAt,
    DateTimeOffset? EndedAt,
    double? DurationSeconds,
    bool Complete,
    bool Official,
    bool Favorite,
    int? PlayerPosition,
    int? PlayerBestLapMs,
    string? PlayerName,
    int? PlayerNumber,
    int? TotalLaps,
    long SizeBytes);

/// <summary>
/// Client for the local Node.js history sidecar (tres-history.mjs +
/// node:sqlite). The sidecar is the sole owner of history.db; this client
/// only talks HTTP on 127.0.0.1 with a per-start token. Every failure is
/// reported through <see cref="UnavailableReason"/> and never thrown into
/// the live telemetry path: if history is down, the reader keeps working.
/// </summary>
public sealed class HistoryClient : IDisposable
{
    private readonly HttpClient _http = new() { Timeout = TimeSpan.FromSeconds(10) };
    private Process? _process;
    private string? _baseUrl;
    private string _token = string.Empty;
    private readonly SemaphoreSlim _startGate = new(1, 1);

    public bool IsAvailable => _baseUrl is not null;
    public string? UnavailableReason { get; private set; } = "historial aún no iniciado";

    public static string DatabasePath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "T-ReS-MS", "history.db");

    private static (string? Node, string? Script) LocateSidecar()
    {
        var baseDir = AppContext.BaseDirectory;
        var bundledNode = Path.Combine(baseDir, "history", "node.exe");
        var bundledScript = Path.Combine(baseDir, "history", "tres-history.mjs");
        if (File.Exists(bundledScript))
            return (File.Exists(bundledNode) ? bundledNode : "node", bundledScript);

        // Development layout: run from the repo with Node on PATH.
        var devScript = Path.GetFullPath(Path.Combine(
            baseDir, "..", "..", "..", "..", "history-sidecar", "tres-history.mjs"));
        return File.Exists(devScript) ? ("node", devScript) : (null, null);
    }

    public async Task<bool> EnsureStartedAsync(CancellationToken cancellationToken = default)
    {
        if (_baseUrl is not null)
            return true;
        await _startGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (_baseUrl is not null)
                return true;
            var (node, script) = LocateSidecar();
            if (node is null || script is null)
            {
                UnavailableReason = "no se encontró el sidecar de historial (history/tres-history.mjs)";
                return false;
            }

            _token = Guid.NewGuid().ToString("N");
            Directory.CreateDirectory(Path.GetDirectoryName(DatabasePath)!);
            var startInfo = new ProcessStartInfo
            {
                FileName = node,
                Arguments = $"\"{script}\" --db \"{DatabasePath}\" --token {_token}",
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                CreateNoWindow = true
            };
            _process = Process.Start(startInfo);
            if (_process is null)
            {
                UnavailableReason = "no se pudo arrancar Node.js para el historial";
                return false;
            }

            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
            while (!timeout.IsCancellationRequested)
            {
                var line = await _process.StandardOutput.ReadLineAsync(timeout.Token)
                    .ConfigureAwait(false);
                if (line is null)
                    break;
                if (line.StartsWith("READY ", StringComparison.Ordinal) &&
                    int.TryParse(line.AsSpan(6), out var port))
                {
                    _baseUrl = $"http://127.0.0.1:{port}";
                    UnavailableReason = null;
                    return true;
                }
            }

            UnavailableReason = "el sidecar de historial no respondió al arrancar";
            StopProcess();
            return false;
        }
        catch (Exception ex) when (ex is IOException or InvalidOperationException or
                                       OperationCanceledException or System.ComponentModel.Win32Exception)
        {
            UnavailableReason = $"historial no disponible: {ex.Message}";
            StopProcess();
            return false;
        }
        finally
        {
            _startGate.Release();
        }
    }

    private async Task<JsonDocument?> SendAsync(
        HttpMethod method, string path, string? jsonBody, CancellationToken cancellationToken)
    {
        if (!await EnsureStartedAsync(cancellationToken).ConfigureAwait(false))
            return null;
        try
        {
            using var request = new HttpRequestMessage(method, _baseUrl + path);
            request.Headers.Add("x-tres-token", _token);
            if (jsonBody is not null)
                request.Content = new StringContent(jsonBody, Encoding.UTF8, "application/json");
            using var response = await _http.SendAsync(request, cancellationToken).ConfigureAwait(false);
            var text = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode)
            {
                UnavailableReason = $"historial: HTTP {(int)response.StatusCode} {text}";
                return null;
            }

            UnavailableReason = null;
            return JsonDocument.Parse(text);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or JsonException)
        {
            UnavailableReason = $"historial no disponible: {ex.Message}";
            _baseUrl = null;
            StopProcess();
            return null;
        }
    }

    public async Task<bool> IngestAsync(string jsonBody, CancellationToken cancellationToken = default)
    {
        using var result = await SendAsync(HttpMethod.Post, "/ingest", jsonBody, cancellationToken)
            .ConfigureAwait(false);
        return result is not null;
    }

    public async Task<IReadOnlyList<HistorySessionSummary>> ListSessionsAsync(
        CancellationToken cancellationToken = default)
    {
        using var result = await SendAsync(HttpMethod.Get, "/sessions", null, cancellationToken)
            .ConfigureAwait(false);
        if (result is null)
            return Array.Empty<HistorySessionSummary>();
        var sessions = new List<HistorySessionSummary>();
        foreach (var item in result.RootElement.GetProperty("sessions").EnumerateArray())
            sessions.Add(ParseSummary(item));
        return sessions;
    }

    public async Task<JsonDocument?> SessionDetailAsync(
        string id, CancellationToken cancellationToken = default) =>
        await SendAsync(HttpMethod.Get, $"/sessions/{Uri.EscapeDataString(id)}", null, cancellationToken)
            .ConfigureAwait(false);

    public async Task<JsonDocument?> CircuitStatsAsync(
        string simulator, string track, string sessionType, string excludeId,
        CancellationToken cancellationToken = default) =>
        await SendAsync(HttpMethod.Get,
            $"/circuit-stats?simulator={Uri.EscapeDataString(simulator)}" +
            $"&track={Uri.EscapeDataString(track)}&sessionType={Uri.EscapeDataString(sessionType)}" +
            $"&exclude={Uri.EscapeDataString(excludeId)}",
            null, cancellationToken).ConfigureAwait(false);

    public async Task<bool> SetFavoriteAsync(string id, bool favorite,
        CancellationToken cancellationToken = default)
    {
        using var result = await SendAsync(HttpMethod.Post, "/favorite",
            JsonSerializer.Serialize(new { id, favorite }), cancellationToken).ConfigureAwait(false);
        return result is not null;
    }

    public async Task<bool> DeleteAsync(string id, CancellationToken cancellationToken = default)
    {
        using var result = await SendAsync(HttpMethod.Post, "/delete",
            JsonSerializer.Serialize(new { id }), cancellationToken).ConfigureAwait(false);
        return result is not null;
    }

    public async Task ApplyRetentionAsync(int maxSessions, long maxBytes,
        CancellationToken cancellationToken = default)
    {
        using var result = await SendAsync(HttpMethod.Post, "/retention",
            JsonSerializer.Serialize(new { maxSessions, maxBytes }), cancellationToken)
            .ConfigureAwait(false);
    }

    internal static HistorySessionSummary ParseSummary(JsonElement item) => new(
        item.GetProperty("id").GetString() ?? string.Empty,
        item.GetProperty("simulator").GetString() ?? string.Empty,
        NullableString(item, "track"),
        NullableString(item, "layout"),
        NullableString(item, "sessionType"),
        NullableString(item, "detail"),
        DateTimeOffset.TryParse(item.GetProperty("startedAt").GetString(), out var started)
            ? started : DateTimeOffset.MinValue,
        DateTimeOffset.TryParse(NullableString(item, "endedAt"), out var ended) ? ended : null,
        NullableDouble(item, "durationSeconds"),
        item.GetProperty("complete").GetBoolean(),
        item.GetProperty("official").GetBoolean(),
        item.GetProperty("favorite").GetBoolean(),
        NullableInt(item, "playerPosition"),
        NullableInt(item, "playerBestLapMs"),
        NullableString(item, "playerName"),
        NullableInt(item, "playerNumber"),
        NullableInt(item, "totalLaps"),
        item.TryGetProperty("sizeBytes", out var size) && size.ValueKind == JsonValueKind.Number
            ? size.GetInt64() : 0);

    internal static string? NullableString(JsonElement item, string name) =>
        item.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String
            ? value.GetString() : null;

    internal static int? NullableInt(JsonElement item, string name) =>
        item.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.Number
            ? value.GetInt32() : null;

    internal static double? NullableDouble(JsonElement item, string name) =>
        item.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.Number
            ? value.GetDouble() : null;

    private void StopProcess()
    {
        try
        {
            if (_process is { HasExited: false })
                _process.Kill(entireProcessTree: true);
        }
        catch
        {
            // Already gone; shutdown continues.
        }

        _process?.Dispose();
        _process = null;
    }

    public void Dispose()
    {
        StopProcess();
        _http.Dispose();
        _startGate.Dispose();
    }
}
