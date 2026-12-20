using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using TReS.Domain;

namespace TReS.Adapters.EVO;

public sealed record EvoServerLogCar(
    string CarId,
    string DriverName,
    string? CarModel,
    int CompletedLaps,
    TimeSpan? LastLap,
    TimeSpan? BestLap,
    int? OverallPosition,
    GapMeasurement? Gap,
    DateTimeOffset? LastUpdatedAt)
{
    /// <summary>Interval to the car ahead in best-lap order (practice/qualifying).</summary>
    public GapMeasurement? IntervalGap { get; init; }
}

public sealed record EvoServerLogSnapshot(
    SessionPhase Phase,
    IReadOnlyList<EvoServerLogCar> Cars,
    DateTimeOffset SourceTimestamp,
    DateTimeOffset LastStateAt,
    string? SessionId,
    int? PlayersOnline,
    bool IsProvisional);

/// <summary>
/// Reads the dedicated-server text log. Practice/qualifying order is derived from best lap;
/// race classification is intentionally left unknown because the log has no continuous position field.
/// </summary>
public static class EvoServerLogParser
{
    private const int MaximumTailBytes = 2 * 1024 * 1024;
    private static readonly Regex Prefix = new(
        @"^\[(?<timestamp>[^\]]+)\]\s+\[[^\]]+\]\s+\[[^\]]+\]\s?(?<message>.*)$",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);
    private static readonly Regex SessionStart = new(
        @"(?:PracticeRemote|TimeAttackRemote|RaceRemote|QualifyingRemote)\s+.+\s+created",
        RegexOptions.Compiled | RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    private static readonly Regex CarDriver = new(
        @"Car\s+\[(?<id>[^\]]+)\].*?for driver\s+(?<driver>.*?)\s+\[",
        RegexOptions.Compiled | RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    private static readonly Regex Connect = new(
        @"(?<steam>\d+)\s+connected\s+\((?:true|false)\)\s+on car\s+(?<car>[^,]+),\s+with new carId\s+(?<id>\S+)",
        RegexOptions.Compiled | RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    private static readonly Regex NewLap = new(
        @"New lap carId\s+(?<id>[^:]+):\s*(?<minutes>\d{1,2}):(?<seconds>\d{2}(?:\.\d+)?)",
        RegexOptions.Compiled | RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    private static readonly Regex Players = new(
        @"Server updated:\s*(?<count>\d+)\s+players",
        RegexOptions.Compiled | RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    public static bool TryReadFile(
        string path,
        DateTimeOffset now,
        TimeSpan maximumAge,
        out EvoServerLogSnapshot? snapshot)
    {
        snapshot = null;
        if (string.IsNullOrWhiteSpace(path) || !File.Exists(path))
            return false;

        try
        {
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read,
                FileShare.ReadWrite | FileShare.Delete);
            if (stream.Length <= 0)
                return false;

            var start = Math.Max(0, stream.Length - MaximumTailBytes);
            stream.Position = start;
            using var reader = new StreamReader(stream, Encoding.UTF8, detectEncodingFromByteOrderMarks: true,
                bufferSize: 16 * 1024, leaveOpen: true);
            var text = reader.ReadToEnd();
            if (start > 0)
            {
                var firstLineEnd = text.IndexOf('\n');
                if (firstLineEnd >= 0)
                    text = text[(firstLineEnd + 1)..];
            }

            return TryParse(text, now, maximumAge, out snapshot);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    public static bool TryParse(
        string logText,
        DateTimeOffset now,
        TimeSpan maximumAge,
        out EvoServerLogSnapshot? snapshot)
    {
        snapshot = null;
        if (string.IsNullOrWhiteSpace(logText) || maximumAge <= TimeSpan.Zero)
            return false;

        var lines = new List<ParsedLine>();
        foreach (var raw in logText.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries))
        {
            var match = Prefix.Match(raw.Trim());
            if (!match.Success ||
                !DateTimeOffset.TryParse(match.Groups["timestamp"].Value, CultureInfo.InvariantCulture,
                    DateTimeStyles.AssumeLocal, out var timestamp))
                continue;
            lines.Add(new ParsedLine(timestamp, match.Groups["message"].Value.Trim()));
        }

        if (lines.Count == 0)
            return false;

        var driverNames = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var carModels = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var lapEvents = new Dictionary<string, List<LapEvent>>(StringComparer.OrdinalIgnoreCase);
        var lastStateAt = DateTimeOffset.MinValue;
        var activeStartIndex = 0;
        var sessionStartAt = (DateTimeOffset?)null;
        var phase = SessionPhase.Unknown;
        int? playersOnline = null;

        for (var index = 0; index < lines.Count; index++)
        {
            var line = lines[index];
            var message = line.Message;

            if (message.Contains("Season Definition", StringComparison.OrdinalIgnoreCase) ||
                message.Contains("END_SESSION", StringComparison.OrdinalIgnoreCase) ||
                message.Contains("OnExitGamemode", StringComparison.OrdinalIgnoreCase) ||
                message.Contains("chaging GameMode", StringComparison.OrdinalIgnoreCase))
            {
                activeStartIndex = index + 1;
                sessionStartAt = line.Timestamp;
                phase = SessionPhase.Unknown;
            }

            if (SessionStart.IsMatch(message))
            {
                activeStartIndex = index + 1;
                sessionStartAt = line.Timestamp;
                phase = MapPhase(message);
            }

            var driverMatch = CarDriver.Match(message);
            if (driverMatch.Success)
            {
                var id = NormalizeCarId(driverMatch.Groups["id"].Value);
                if (id.Length > 0)
                    driverNames[id] = driverMatch.Groups["driver"].Value.Trim();
                lastStateAt = line.Timestamp;
            }

            var connectMatch = Connect.Match(message);
            if (connectMatch.Success)
            {
                var id = NormalizeCarId(connectMatch.Groups["id"].Value);
                if (id.Length > 0)
                    carModels[id] = connectMatch.Groups["car"].Value.Trim();
                lastStateAt = line.Timestamp;
            }

            var playersMatch = Players.Match(message);
            if (playersMatch.Success && int.TryParse(playersMatch.Groups["count"].Value, out var count))
            {
                playersOnline = count;
                lastStateAt = line.Timestamp;
            }

            if (index < activeStartIndex)
                continue;

            var lapMatch = NewLap.Match(message);
            if (!lapMatch.Success)
                continue;

            var carId = NormalizeCarId(lapMatch.Groups["id"].Value);
            if (carId.Length == 0 ||
                !int.TryParse(lapMatch.Groups["minutes"].Value, out var minutes) ||
                !double.TryParse(lapMatch.Groups["seconds"].Value, NumberStyles.AllowDecimalPoint,
                    CultureInfo.InvariantCulture, out var seconds))
                continue;

            var lapTime = TimeSpan.FromMilliseconds(Math.Round((minutes * 60 + seconds) * 1000));
            if (lapTime <= TimeSpan.Zero || lapTime > TimeSpan.FromMinutes(10))
                continue;

            if (!lapEvents.TryGetValue(carId, out var events))
            {
                events = new List<LapEvent>();
                lapEvents.Add(carId, events);
            }
            events.Add(new LapEvent(lapTime, line.Timestamp));
            lastStateAt = line.Timestamp;
        }

        if (lastStateAt == DateTimeOffset.MinValue ||
            now - lastStateAt > maximumAge ||
            lastStateAt > now.AddSeconds(2) ||
            lapEvents.Count == 0)
            return false;

        var cars = lapEvents.Select(pair =>
        {
            var orderedLaps = pair.Value;
            var best = orderedLaps.Min(item => item.Time);
            var last = orderedLaps[^1];
            return new EvoServerLogCar(
                pair.Key,
                driverNames.TryGetValue(pair.Key, out var driver) && !string.IsNullOrWhiteSpace(driver)
                    ? driver : $"EVO entry {pair.Key[..Math.Min(8, pair.Key.Length)]}",
                carModels.TryGetValue(pair.Key, out var model) ? model : null,
                orderedLaps.Count,
                last.Time,
                best,
                null,
                null,
                last.Timestamp);
        }).ToList();

        if (phase is SessionPhase.Practice or SessionPhase.Qualifying or SessionPhase.TimeAttack)
        {
            cars = cars.OrderBy(car => car.BestLap ?? TimeSpan.MaxValue).ToList();
            var leaderBest = cars[0].BestLap;
            for (var index = 0; index < cars.Count; index++)
            {
                var car = cars[index];
                var gap = car.BestLap is TimeSpan bestLap && leaderBest is TimeSpan leader
                    ? new GapMeasurement(Math.Max(0, (bestLap - leader).TotalSeconds),
                        GapKind.TimeToLeader, GapUnit.Seconds)
                    : null;
                // In best-lap order the interval is the difference between
                // consecutive leader gaps, regardless of laps completed.
                var previousGap = index > 0 ? cars[index - 1].Gap : null;
                var interval = gap is not null && previousGap is not null &&
                        gap.Value >= previousGap.Value
                    ? new GapMeasurement(gap.Value - previousGap.Value,
                        GapKind.TimeToCarAhead, GapUnit.Seconds)
                    : null;
                cars[index] = car with
                {
                    OverallPosition = index + 1,
                    Gap = gap,
                    IntervalGap = interval
                };
            }
        }

        snapshot = new EvoServerLogSnapshot(
            phase,
            cars,
            now,
            lastStateAt,
            sessionStartAt is DateTimeOffset started ? $"evo-log:{started.ToUnixTimeMilliseconds()}" : null,
            playersOnline,
            true);
        return true;
    }

    internal static string NormalizeCarId(string value) =>
        value.Trim().Trim('{', '}').Replace("-", "", StringComparison.Ordinal).ToLowerInvariant();

    private static SessionPhase MapPhase(string message)
    {
        if (message.Contains("RaceRemote", StringComparison.OrdinalIgnoreCase))
            return SessionPhase.Race;
        if (message.Contains("QualifyingRemote", StringComparison.OrdinalIgnoreCase))
            return SessionPhase.Qualifying;
        if (message.Contains("TimeAttackRemote", StringComparison.OrdinalIgnoreCase))
            return SessionPhase.TimeAttack;
        if (message.Contains("PracticeRemote", StringComparison.OrdinalIgnoreCase))
            return SessionPhase.Practice;
        return SessionPhase.Unknown;
    }

    private sealed record ParsedLine(DateTimeOffset Timestamp, string Message);
    private sealed record LapEvent(TimeSpan Time, DateTimeOffset Timestamp);
}
