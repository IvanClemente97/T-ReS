using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using TReS.Domain;

namespace TReS.App;

/// <summary>
/// Automatic session recording for the HISTORIAL tab. Fed with every live
/// snapshot from the dashboard; it never blocks the UI: samples accumulate
/// in memory and flush to the Node.js sidecar in blocks every few seconds.
/// A new session identity closes the previous recording; closing the race
/// from the UI closes it too and suppresses that identity until it changes.
/// If the sidecar is unavailable the queue is dropped with a visible
/// reason instead of growing without bound.
/// </summary>
public sealed class HistoryRecorder
{
    private static readonly TimeSpan FlushInterval = TimeSpan.FromSeconds(5);
    private static readonly TimeSpan PlayerSampleInterval = TimeSpan.FromMilliseconds(50); // 20 Hz
    private static readonly TimeSpan RivalSampleInterval = TimeSpan.FromMilliseconds(500); // 2 Hz

    private readonly HistoryClient _client;
    private readonly object _gate = new();
    private string? _identity;
    private string? _suppressedIdentity;
    private string? _sessionId;
    private DateTimeOffset _startedAt;
    private DateTimeOffset _lastFlush = DateTimeOffset.MinValue;
    private DateTimeOffset _lastPlayerSample = DateTimeOffset.MinValue;
    private DateTimeOffset _lastRivalSample = DateTimeOffset.MinValue;
    private int _playerChunkSeq;
    private int _rivalChunkSeq;
    private int _eventSeq;
    private int _noteSeq;
    private int _changeSeq;
    private readonly List<JsonArray> _playerSamples = new();
    private readonly List<JsonArray> _rivalSamples = new();
    private readonly HashSet<string> _sentLapKeys = new();
    private readonly HashSet<string> _sentEventKeys = new();
    private CarSetup? _lastSetup;
    private TimeSpan? _bestSectorAtChange;
    private string? _pendingVerdictField;
    private bool _finalSent;
    private bool _headerSent;
    private SessionSnapshot? _lastSnapshot;
    private DateTimeOffset _lastProcessedUtc = DateTimeOffset.MinValue;
    private readonly Dictionary<string, int> _lastCompletedLaps = new();
    private JsonObject? _pendingPayload;
    private Task _flushTask = Task.CompletedTask;

    public HistoryRecorder(HistoryClient client) => _client = client;

    public string? StatusText { get; private set; }

    private static string IdentityOf(SessionSnapshot snapshot) =>
        // LMU native (SessionId set) and LMU-Socket (null) are the same
        // session: identity by simulator+track+phase so switching source
        // mid-session does not fragment the recording.
        snapshot.SimulatorId == "lmu"
            ? $"lmu|{snapshot.TrackId}|{snapshot.TrackName}|{snapshot.Phase}"
            : $"{snapshot.SimulatorId}|{snapshot.SessionId}|{snapshot.TrackId}|{snapshot.TrackName}|{snapshot.Phase}|{snapshot.SessionDetail}";

    public void Observe(SessionSnapshot snapshot, IReadOnlyList<string> engineerNotes)
    {
        lock (_gate)
        {
            var identity = IdentityOf(snapshot);
            // Session finishing changes Phase: keep recording into the same
            // session so the derived final classification lands in it,
            // instead of opening a new empty fragment.
            if (snapshot.Phase == SessionPhase.Finished && _identity is not null &&
                _lastSnapshot is not null &&
                _lastSnapshot.SimulatorId == snapshot.SimulatorId &&
                _lastSnapshot.TrackName == snapshot.TrackName)
                identity = _identity;
            if (identity == _suppressedIdentity)
                return;
            if (identity != _identity)
            {
                CloseLocked(complete: false);
                _identity = identity;
                _suppressedIdentity = null;
                _sessionId = Guid.NewGuid().ToString("N");
                _startedAt = DateTimeOffset.UtcNow;
                _playerChunkSeq = 0;
                _rivalChunkSeq = 0;
                _eventSeq = 0;
                _noteSeq = 0;
                _changeSeq = 0;
                _sentLapKeys.Clear();
                _sentEventKeys.Clear();
                _lastCompletedLaps.Clear();
                _lastSnapshot = null;
                _lastSetup = null;
                _finalSent = false;
                _headerSent = false;
            }

            // Observe is called every render frame (60 Hz); building the
            // payload dictionaries that often saturated the UI thread and
            // starved the map. 20 Hz matches the player sample rate; laps,
            // events and the final classification land at most 50 ms later.
            // Engineer notes and phase changes always process immediately.
            var observedAt = DateTimeOffset.UtcNow;
            if (engineerNotes.Count == 0 &&
                snapshot.Phase != SessionPhase.Finished &&
                observedAt - _lastProcessedUtc < PlayerSampleInterval)
            {
                _lastSnapshot = snapshot;
                return;
            }
            _lastProcessedUtc = observedAt;
            _lastSnapshot = snapshot;
            var payload = PayloadLocked(snapshot);
            CollectParticipants(snapshot, payload);
            CollectLaps(snapshot, payload);
            CollectEvents(snapshot, payload);
            CollectSetup(snapshot, payload);
            foreach (var note in engineerNotes)
                AddNote(payload, "engineer", note);
            CollectSamples(snapshot);
            CollectFinal(snapshot, payload);
            payload["summary"] = SummaryOf(snapshot);
            _pendingPayload = payload;

            var now = DateTimeOffset.UtcNow;
            if (now - _lastFlush >= FlushInterval && _flushTask.IsCompleted)
                FlushLocked(now, close: null);
        }
    }

    /// <summary>UI "Cerrar carrera": close the recording and do not restart it for this identity.</summary>
    public void CloseAndSuppress()
    {
        lock (_gate)
        {
            _suppressedIdentity = _identity;
            CloseLocked(complete: false);
            _identity = null;
        }
    }

    /// <summary>App shutdown: flush what is queued and close as incomplete.</summary>
    public async Task ShutdownAsync()
    {
        Task flush;
        lock (_gate)
        {
            CloseLocked(complete: false);
            flush = _flushTask;
        }

        try
        {
            await flush.WaitAsync(TimeSpan.FromSeconds(5)).ConfigureAwait(false);
        }
        catch
        {
            // Shutdown continues; the session stays incomplete but analysable.
        }
    }

    private void CloseLocked(bool complete)
    {
        if (_sessionId is null || _pendingPayload is null)
            return;
        var payload = _pendingPayload;
        if (!_finalSent && _lastSnapshot is not null)
            CollectDerivedFinal(_lastSnapshot, payload);
        payload["close"] = new JsonObject
        {
            ["endedAt"] = DateTimeOffset.UtcNow.ToString("o", CultureInfo.InvariantCulture),
            ["complete"] = complete || _finalSent,
            ["durationSeconds"] = (DateTimeOffset.UtcNow - _startedAt).TotalSeconds
        };
        AttachChunks(payload);
        SendLocked(payload);
        _pendingPayload = null;
        _sessionId = null;
    }

    private void FlushLocked(DateTimeOffset now, JsonObject? close)
    {
        if (_pendingPayload is null)
            return;
        _lastFlush = now;
        var payload = _pendingPayload;
        _pendingPayload = null;
        AttachChunks(payload);
        if (close is not null)
            payload["close"] = close;
        SendLocked(payload);
    }

    private void SendLocked(JsonObject payload)
    {
        var json = payload.ToJsonString();
        var previous = _flushTask;
        _flushTask = Task.Run(async () =>
        {
            try { await previous.ConfigureAwait(false); } catch { /* keep queue moving */ }
            var ok = await _client.IngestAsync(json).ConfigureAwait(false);
            StatusText = ok ? null : _client.UnavailableReason;
        });
    }

    private JsonObject PayloadLocked(SessionSnapshot snapshot)
    {
        var player = snapshot.Cars.FirstOrDefault(car => car.IsPlayer);
        var payload = _pendingPayload ?? new JsonObject();
        if (!_headerSent)
        {
            _headerSent = true;
            payload["session"] = new JsonObject
            {
                ["id"] = _sessionId,
                ["simulator"] = snapshot.SimulatorId,
                ["track"] = snapshot.TrackName,
                ["layout"] = snapshot.TrackLayout,
                ["sessionType"] = PhaseLabel(snapshot.Phase),
                ["detail"] = snapshot.SessionDetail,
                ["packetFormat"] = snapshot.PacketFormat,
                ["startedAt"] = _startedAt.ToString("o", CultureInfo.InvariantCulture),
                ["playerName"] = player?.Driver.DisplayName,
                ["playerNumber"] = player?.RaceNumber,
                ["totalLaps"] = snapshot.TotalLaps
            };
        }
        else
        {
            payload["session"] = new JsonObject { ["id"] = _sessionId, ["simulator"] = snapshot.SimulatorId };
        }

        return payload;
    }

    private static string PhaseLabel(SessionPhase phase) => phase switch
    {
        SessionPhase.Race => "Carrera",
        SessionPhase.Qualifying => "Clasificación",
        SessionPhase.Practice => "Práctica",
        SessionPhase.Hotlap => "Hotlap",
        SessionPhase.TimeAttack => "Contrarreloj",
        SessionPhase.Warmup => "Warmup",
        SessionPhase.Finished => "Finalizada",
        _ => "Sesión"
    };

    private static JsonArray ArrayOf(JsonObject payload, string key)
    {
        if (payload[key] is JsonArray existing)
            return existing;
        var created = new JsonArray();
        payload[key] = created;
        return created;
    }

    private static void CollectParticipants(SessionSnapshot snapshot, JsonObject payload)
    {
        var array = new JsonArray();
        foreach (var car in snapshot.Cars)
        {
            array.Add(new JsonObject
            {
                ["id"] = car.ParticipantId ?? car.Driver.DriverId,
                ["name"] = car.Driver.DisplayName,
                ["raceNumber"] = car.RaceNumber,
                ["team"] = car.Driver.TeamName,
                ["vehicleClass"] = car.Driver.VehicleClass,
                ["carModel"] = car.Driver.CarModel,
                ["teamColor"] = car.TeamColor,
                ["isPlayer"] = car.IsPlayer
            });
        }

        payload["participants"] = array;
    }

    private void CollectLaps(SessionSnapshot snapshot, JsonObject payload)
    {
        var array = ArrayOf(payload, "laps");
        foreach (var (participantId, laps) in snapshot.LapHistoryByParticipant)
        {
            foreach (var lap in laps)
            {
                var key = $"{participantId}|{lap.LapNumber}|{(int)lap.LapTime.TotalMilliseconds}";
                if (!_sentLapKeys.Add(key))
                    continue;
                array.Add(new JsonObject
                {
                    ["participantId"] = participantId,
                    ["lapNumber"] = lap.LapNumber,
                    ["lapMs"] = (int)lap.LapTime.TotalMilliseconds,
                    ["sector1Ms"] = lap.Sector1 is TimeSpan s1 ? (int)s1.TotalMilliseconds : null,
                    ["sector2Ms"] = lap.Sector2 is TimeSpan s2 ? (int)s2.TotalMilliseconds : null,
                    ["sector3Ms"] = lap.Sector3 is TimeSpan s3 ? (int)s3.TotalMilliseconds : null,
                    ["valid"] = lap.Valid,
                    ["compound"] = lap.Compound
                });
            }
        }

        // Sims without per-car lap history (LMU native/socket, rF2, AMS2,
        // ACC…): derive each completed lap from CompletedLaps + LastLap +
        // last-lap sectors, for every car. This is what makes LMU laps,
        // sectors and the final classification exist in HISTORIAL at all.
        if (snapshot.LapHistoryByParticipant.Count == 0)
        {
            foreach (var car in snapshot.Cars)
            {
                var participantId = car.ParticipantId ?? car.Driver.DriverId;
                if (car.CompletedLaps is not int completed || completed <= 0 ||
                    car.LastLap is not TimeSpan lastLap || lastLap <= TimeSpan.Zero)
                {
                    if (car.CompletedLaps is int seen)
                        _lastCompletedLaps[participantId] = Math.Max(
                            _lastCompletedLaps.GetValueOrDefault(participantId), seen);
                    continue;
                }
                var previous = _lastCompletedLaps.TryGetValue(participantId, out var prev)
                    ? prev : completed - 1; // first sighting: last lap is real
                _lastCompletedLaps[participantId] = completed;
                if (completed <= previous)
                    continue;
                var key = $"{participantId}|{completed}|{(int)lastLap.TotalMilliseconds}";
                if (!_sentLapKeys.Add(key))
                    continue;
                array.Add(new JsonObject
                {
                    ["participantId"] = participantId,
                    ["lapNumber"] = completed,
                    ["lapMs"] = (int)lastLap.TotalMilliseconds,
                    ["sector1Ms"] = car.Sector1Time is TimeSpan s1 ? (int)s1.TotalMilliseconds : null,
                    ["sector2Ms"] = car.Sector2Time is TimeSpan s2 ? (int)s2.TotalMilliseconds : null,
                    ["sector3Ms"] = car.Sector3Time is TimeSpan s3 ? (int)s3.TotalMilliseconds : null,
                    ["valid"] = true,
                    ["compound"] = car.TyreCompound
                });
            }
        }

        // Sims without per-car history: at least the player's laps.
        if (snapshot.LapHistoryByParticipant.Count == 0 && snapshot.PlayerLapHistory.Count > 0)
        {
            var player = snapshot.Cars.FirstOrDefault(car => car.IsPlayer);
            if (player is null)
                return;
            var participantId = player.ParticipantId ?? player.Driver.DriverId;
            for (var i = 0; i < snapshot.PlayerLapHistory.Count; i++)
            {
                var lap = snapshot.PlayerLapHistory[i];
                var key = $"{participantId}|{i + 1}|{(int)lap.TotalMilliseconds}";
                if (!_sentLapKeys.Add(key))
                    continue;
                array.Add(new JsonObject
                {
                    ["participantId"] = participantId,
                    ["lapNumber"] = i + 1,
                    ["lapMs"] = (int)lap.TotalMilliseconds,
                    ["valid"] = true,
                    ["compound"] = player.TyreCompound
                });
            }
        }
    }

    private void CollectEvents(SessionSnapshot snapshot, JsonObject payload)
    {
        var array = ArrayOf(payload, "events");
        foreach (var sessionEvent in snapshot.Events)
        {
            var key = $"{sessionEvent.Code}|{sessionEvent.SessionTimeSeconds:0.000}|{sessionEvent.VehicleIndex}|{sessionEvent.Detail}";
            if (!_sentEventKeys.Add(key))
                continue;
            array.Add(new JsonObject
            {
                ["seq"] = _eventSeq++,
                ["code"] = sessionEvent.Code,
                ["label"] = sessionEvent.Label,
                ["detail"] = sessionEvent.Detail,
                ["sessionTime"] = sessionEvent.SessionTimeSeconds,
                ["vehicleIndex"] = sessionEvent.VehicleIndex,
                ["lapNumber"] = sessionEvent.LapNumber
            });
        }
    }

    private void CollectSetup(SessionSnapshot snapshot, JsonObject payload)
    {
        if (snapshot.PlayerSetup is not CarSetup setup)
            return;
        var meta = payload["meta"] as JsonObject ?? new JsonObject();
        meta["playerSetup"] = SetupJson(setup);
        meta["playerTyreSets"] = new JsonArray(snapshot.PlayerTyreSets.Select(set => (JsonNode)new JsonObject
        {
            ["index"] = set.Index,
            ["actual"] = set.ActualCompound,
            ["visual"] = set.VisualCompound,
            ["wear"] = set.WearPercent,
            ["available"] = set.Available,
            ["lifeSpan"] = set.LifeSpanLaps,
            ["usableLife"] = set.UsableLifeLaps,
            ["lapDeltaMs"] = set.LapDeltaMilliseconds,
            ["fitted"] = set.Fitted
        }).ToArray());
        payload["meta"] = meta;

        if (_lastSetup is CarSetup previous)
        {
            foreach (var (field, before, after) in DiffSetup(previous, setup))
            {
                ArrayOf(payload, "setupChanges").Add(new JsonObject
                {
                    ["seq"] = _changeSeq++,
                    ["at"] = DateTimeOffset.UtcNow.ToString("o", CultureInfo.InvariantCulture),
                    ["field"] = field,
                    ["before"] = before,
                    ["after"] = after,
                    ["verdict"] = null
                });
                _pendingVerdictField = field;
                var player = snapshot.Cars.FirstOrDefault(car => car.IsPlayer);
                _bestSectorAtChange = MinSector(player);
            }
        }
        else if (_pendingVerdictField is not null)
        {
            // Verdict arrives with the next payload once sectors improve.
        }

        _lastSetup = setup;

        // Judge the last change against the player's best sector since.
        if (_pendingVerdictField is not null && _bestSectorAtChange is TimeSpan reference)
        {
            var player = snapshot.Cars.FirstOrDefault(car => car.IsPlayer);
            var current = MinSector(player);
            if (current is TimeSpan value && value != reference)
            {
                var delta = (value - reference).TotalSeconds;
                ArrayOf(payload, "setupChanges").Add(new JsonObject
                {
                    ["seq"] = _changeSeq - 1,
                    ["field"] = _pendingVerdictField,
                    ["verdict"] = delta < 0
                        ? $"Mejora ({delta:0.000} s en su mejor sector)"
                        : $"Sin mejora (+{delta:0.000} s en su mejor sector)"
                });
                _pendingVerdictField = null;
            }
        }
    }

    private static TimeSpan? MinSector(CarTelemetry? player)
    {
        if (player is null)
            return null;
        var sectors = new[] { player.BestSector1Time, player.BestSector2Time, player.BestSector3Time }
            .Where(s => s is not null).Select(s => s!.Value).ToArray();
        return sectors.Length == 0 ? null : sectors.Min();
    }

    private static IEnumerable<(string Field, string Before, string After)> DiffSetup(
        CarSetup before, CarSetup after)
    {
        string F(double value) => value.ToString("0.00", CultureInfo.InvariantCulture);
        var fields = new (string, string, string)[]
        {
            ("Alerón delantero", $"{before.FrontWing}", $"{after.FrontWing}"),
            ("Alerón trasero", $"{before.RearWing}", $"{after.RearWing}"),
            ("Diferencial con gas", $"{before.DifferentialOnThrottlePercent}%", $"{after.DifferentialOnThrottlePercent}%"),
            ("Diferencial sin gas", $"{before.DifferentialOffThrottlePercent}%", $"{after.DifferentialOffThrottlePercent}%"),
            ("Caída delantera", F(before.FrontCamberDegrees), F(after.FrontCamberDegrees)),
            ("Caída trasera", F(before.RearCamberDegrees), F(after.RearCamberDegrees)),
            ("Convergencia delantera", F(before.FrontToeDegrees), F(after.FrontToeDegrees)),
            ("Convergencia trasera", F(before.RearToeDegrees), F(after.RearToeDegrees)),
            ("Suspensión delantera", $"{before.FrontSuspension}", $"{after.FrontSuspension}"),
            ("Suspensión trasera", $"{before.RearSuspension}", $"{after.RearSuspension}"),
            ("Barra estabilizadora delantera", $"{before.FrontAntiRollBar}", $"{after.FrontAntiRollBar}"),
            ("Barra estabilizadora trasera", $"{before.RearAntiRollBar}", $"{after.RearAntiRollBar}"),
            ("Altura delantera", $"{before.FrontRideHeight}", $"{after.FrontRideHeight}"),
            ("Altura trasera", $"{before.RearRideHeight}", $"{after.RearRideHeight}"),
            ("Presión de freno", $"{before.BrakePressurePercent}%", $"{after.BrakePressurePercent}%"),
            ("Reparto de freno", $"{before.BrakeBiasPercent}%", $"{after.BrakeBiasPercent}%"),
            ("Freno motor", $"{before.EngineBrakingPercent}", $"{after.EngineBrakingPercent}"),
            ("Presiones delanteras (psi)",
                $"{F(before.TyrePressuresPsi[0])}/{F(before.TyrePressuresPsi[1])}",
                $"{F(after.TyrePressuresPsi[0])}/{F(after.TyrePressuresPsi[1])}"),
            ("Presiones traseras (psi)",
                $"{F(before.TyrePressuresPsi[2])}/{F(before.TyrePressuresPsi[3])}",
                $"{F(after.TyrePressuresPsi[2])}/{F(after.TyrePressuresPsi[3])}")
        };
        return fields.Where(field => field.Item2 != field.Item3);
    }

    private static JsonObject SetupJson(CarSetup setup) => new()
    {
        ["frontWing"] = setup.FrontWing,
        ["rearWing"] = setup.RearWing,
        ["diffOn"] = setup.DifferentialOnThrottlePercent,
        ["diffOff"] = setup.DifferentialOffThrottlePercent,
        ["frontCamber"] = setup.FrontCamberDegrees,
        ["rearCamber"] = setup.RearCamberDegrees,
        ["frontToe"] = setup.FrontToeDegrees,
        ["rearToe"] = setup.RearToeDegrees,
        ["frontSuspension"] = setup.FrontSuspension,
        ["rearSuspension"] = setup.RearSuspension,
        ["frontArb"] = setup.FrontAntiRollBar,
        ["rearArb"] = setup.RearAntiRollBar,
        ["frontHeight"] = setup.FrontRideHeight,
        ["rearHeight"] = setup.RearRideHeight,
        ["brakePressure"] = setup.BrakePressurePercent,
        ["brakeBias"] = setup.BrakeBiasPercent,
        ["engineBraking"] = setup.EngineBrakingPercent,
        ["pressuresPsi"] = new JsonArray(setup.TyrePressuresPsi.Select(p => (JsonNode)JsonValue.Create(p)).ToArray()),
        ["fuelLoadKg"] = setup.FuelLoadKg
    };

    private void AddNote(JsonObject payload, string kind, string text)
    {
        ArrayOf(payload, "notes").Add(new JsonObject
        {
            ["seq"] = _noteSeq++,
            ["at"] = DateTimeOffset.UtcNow.ToString("o", CultureInfo.InvariantCulture),
            ["kind"] = kind,
            ["text"] = text
        });
    }

    private void CollectSamples(SessionSnapshot snapshot)
    {
        var now = snapshot.SourceTimestamp;
        var player = snapshot.Cars.FirstOrDefault(car => car.IsPlayer);
        if (player is not null && now - _lastPlayerSample >= PlayerSampleInterval)
        {
            _lastPlayerSample = now;
            _playerSamples.Add(new JsonArray
            {
                Round((now - _startedAt).TotalSeconds),
                player.SpeedKmh, Round(player.Throttle), Round(player.Brake),
                Round(player.Steering), player.Gear,
                player.DrsActive is bool drs ? (drs ? 1 : 0) : null,
                Round(player.GForceLateral), Round(player.GForceLongitudinal), Round(player.GForceVertical),
                Round(player.WorldPosition?.X ?? player.WorldX),
                Round(player.WorldPosition?.Z ?? player.WorldZ),
                Round(player.LapProgress),
                player.CurrentSector,
                player.TyreCompound, player.TyreAgeLaps,
                Round(player.FuelInTankKg ?? player.FuelLiters),
                // Appended field (index 17): current lap number, so lap
                // analysis does not have to infer it. Older traces lack it.
                player.CompletedLaps is int completed ? JsonValue.Create(completed + 1) : null
            });
        }

        if (now - _lastRivalSample >= RivalSampleInterval)
        {
            _lastRivalSample = now;
            var cars = new JsonArray();
            foreach (var car in snapshot.Cars)
            {
                cars.Add(new JsonArray
                {
                    car.ParticipantId ?? car.Driver.DriverId,
                    car.OverallPosition,
                    Round(car.LeaderGap?.Value), Round(car.IntervalGap?.Value),
                    car.TyreCompound, car.TyreAgeLaps, car.PitStops,
                    Round(car.WorldPosition?.X ?? car.WorldX),
                    Round(car.WorldPosition?.Z ?? car.WorldZ),
                    Round(car.LapProgress)
                });
            }

            _rivalSamples.Add(new JsonArray { Round((now - _startedAt).TotalSeconds), cars });
        }
    }

    private static JsonNode? Round(double? value) =>
        value is double number && double.IsFinite(number)
            ? JsonValue.Create(Math.Round(number, 3))
            : null;

    private void AttachChunks(JsonObject payload)
    {
        var chunks = ArrayOf(payload, "chunks");
        if (_playerSamples.Count > 0)
        {
            chunks.Add(new JsonObject
            {
                ["kind"] = "player",
                ["seq"] = _playerChunkSeq++,
                ["tStart"] = _playerSamples[0][0]?.GetValue<double>() ?? 0,
                ["hz"] = 20,
                ["samples"] = new JsonArray(_playerSamples.Cast<JsonNode>().ToArray())
            });
            _playerSamples.Clear();
        }

        if (_rivalSamples.Count > 0)
        {
            chunks.Add(new JsonObject
            {
                ["kind"] = "rivals",
                ["seq"] = _rivalChunkSeq++,
                ["tStart"] = _rivalSamples[0][0]?.GetValue<double>() ?? 0,
                ["hz"] = 2,
                ["samples"] = new JsonArray(_rivalSamples.Cast<JsonNode>().ToArray())
            });
            _rivalSamples.Clear();
        }
    }

    private void CollectFinal(SessionSnapshot snapshot, JsonObject payload)
    {
        if (_finalSent)
            return;
        if (snapshot.FinalClassification is not { Count: > 0 } final)
        {
            // LMU and friends send no official final packet: when the
            // session finishes, record the last known classification
            // (labelled not official) instead of an empty panel.
            if (snapshot.Phase == SessionPhase.Finished)
                CollectDerivedFinal(snapshot, payload);
            return;
        }
        _finalSent = true;
        var byIndex = snapshot.Cars.ToDictionary(
            car => car.ParticipantId ?? string.Empty, car => car);
        var array = new JsonArray();
        foreach (var entry in final)
        {
            var participantId = $"f1-car:{entry.VehicleIndex}";
            byIndex.TryGetValue(participantId, out var car);
            array.Add(new JsonObject
            {
                ["position"] = entry.Position,
                ["vehicleIndex"] = entry.VehicleIndex,
                ["participantId"] = participantId,
                ["name"] = car?.Driver.DisplayName,
                ["raceNumber"] = car?.RaceNumber,
                ["team"] = car?.Driver.TeamName,
                ["teamColor"] = car?.TeamColor,
                ["isPlayer"] = car?.IsPlayer ?? false,
                ["numLaps"] = entry.NumLaps,
                ["gridPosition"] = entry.GridPosition,
                ["points"] = entry.Points,
                ["pitStops"] = entry.PitStops,
                ["resultStatus"] = entry.ResultStatus,
                ["resultLabel"] = entry.ResultLabel,
                ["bestLapMs"] = entry.BestLap is TimeSpan best ? (int)best.TotalMilliseconds : null,
                ["totalRaceTime"] = entry.TotalRaceTimeSeconds,
                ["penaltiesTime"] = entry.PenaltiesTimeSeconds,
                ["numPenalties"] = entry.NumPenalties,
                ["tyreStints"] = new JsonObject
                {
                    ["compounds"] = new JsonArray(entry.TyreStintCompounds.Select(c => (JsonNode)JsonValue.Create(c)).ToArray()),
                    ["endLaps"] = new JsonArray(entry.TyreStintEndLaps.Select(l => (JsonNode)JsonValue.Create(l)).ToArray())
                }
            });
        }

        payload["finalClassification"] = array;
        payload["finalOfficial"] = true;
    }

    /// <summary>Last-known classification from the live tower (position,
    /// class, laps, gap, best lap). Used for LMU/rF2/AMS2/ACC, which have
    /// no F1-style final packet; flagged finalOfficial=false end to end.</summary>
    private void CollectDerivedFinal(SessionSnapshot snapshot, JsonObject payload)
    {
        if (_finalSent || snapshot.Cars.Count == 0)
            return;
        _finalSent = true;
        var array = new JsonArray();
        foreach (var car in snapshot.Cars
                     .OrderBy(c => c.OverallPosition ?? int.MaxValue))
        {
            array.Add(new JsonObject
            {
                ["position"] = car.OverallPosition,
                ["participantId"] = car.ParticipantId ?? car.Driver.DriverId,
                ["name"] = car.Driver.DisplayName,
                ["raceNumber"] = car.RaceNumber,
                ["team"] = car.Driver.TeamName,
                ["vehicleClass"] = car.Driver.VehicleClass,
                ["carModel"] = car.Driver.CarModel,
                ["teamColor"] = car.TeamColor,
                ["isPlayer"] = car.IsPlayer,
                ["numLaps"] = car.CompletedLaps,
                ["pitStops"] = car.PitStops,
                ["resultLabel"] = "Última clasificación conocida",
                ["bestLapMs"] = car.BestLap is TimeSpan best ? (int)best.TotalMilliseconds : null,
                ["gapSeconds"] = car.LeaderGap is { Unit: GapUnit.Seconds } gap ? gap.Value : null,
                ["lapsBehind"] = car.LeaderGap is { Unit: GapUnit.Laps } laps ? (int)laps.Value : null
            });
        }
        payload["finalClassification"] = array;
        payload["finalOfficial"] = false;
    }

    private JsonObject SummaryOf(SessionSnapshot snapshot)
    {
        var player = snapshot.Cars.FirstOrDefault(car => car.IsPlayer);
        var finalPlayer = snapshot.FinalClassification?.FirstOrDefault(
            entry => player is not null && entry.VehicleIndex.ToString(CultureInfo.InvariantCulture) ==
                     (player.ParticipantId?.Replace("f1-car:", string.Empty) ?? string.Empty));
        return new JsonObject
        {
            ["playerPosition"] = finalPlayer?.Position ?? player?.OverallPosition,
            ["playerBestLapMs"] = player?.BestLap is TimeSpan best
                ? (int)best.TotalMilliseconds : null,
            ["durationSeconds"] = (DateTimeOffset.UtcNow - _startedAt).TotalSeconds
        };
    }
}
