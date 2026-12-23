using System;
using System.Collections.Generic;
using System.Linq;
using TReS.Domain;

namespace TReS.Adapters.F1;

public static class F1SnapshotMapper
{
    public static bool TryCreateSnapshot(
        F1SessionPacket session,
        F1ParticipantsPacket participants,
        F1LapDataPacket lapData,
        DateTimeOffset sourceTimestamp,
        out SessionSnapshot? snapshot) =>
        TryCreateSnapshot(session, participants, lapData, null, null, sourceTimestamp, out snapshot);

    public static bool TryCreateSnapshot(
        F1SessionPacket session,
        F1ParticipantsPacket participants,
        F1LapDataPacket lapData,
        F1EventPacket? fastestLap,
        DateTimeOffset sourceTimestamp,
        out SessionSnapshot? snapshot) =>
        TryCreateSnapshot(session, participants, lapData, fastestLap, null, sourceTimestamp, out snapshot);

    public static bool TryCreateSnapshot(
        F1SessionPacket session,
        F1ParticipantsPacket participants,
        F1LapDataPacket lapData,
        F1EventPacket? fastestLap,
        F1MotionPacket? motion,
        DateTimeOffset sourceTimestamp,
        out SessionSnapshot? snapshot) =>
        TryCreateSnapshot(session, participants, lapData, fastestLap, motion, null, sourceTimestamp, out snapshot);

    public static bool TryCreateSnapshot(
        F1SessionPacket session,
        F1ParticipantsPacket participants,
        F1LapDataPacket lapData,
        F1EventPacket? fastestLap,
        F1MotionPacket? motion,
        IReadOnlyDictionary<byte, uint>? bestLapMillisecondsByCar,
        DateTimeOffset sourceTimestamp,
        out SessionSnapshot? snapshot) =>
        TryCreateSnapshot(session, participants, lapData, fastestLap, motion,
            bestLapMillisecondsByCar, null, null, null, null, sourceTimestamp, out snapshot);

    /// <summary>
    /// Full mapping. The optional packets (Car Telemetry 6, Car Status 7,
    /// Session History 11 per car) only enrich the snapshot: when one is
    /// absent, stale-filtered by the caller, or from another session/format,
    /// its fields stay null instead of rejecting the whole snapshot.
    /// Sector semantics: Sector1/2 are the current lap's sector times from
    /// LapData; Sector3 is the last completed lap's sector 3 from Session
    /// History (LapData never carries a finished sector 3), falling back to
    /// lastLap - sector1 - sector2 only while the car is in sector 1, when
    /// non-zero sector1/2 values can only belong to the previous lap.
    /// </summary>
    public static bool TryCreateSnapshot(
        F1SessionPacket session,
        F1ParticipantsPacket participants,
        F1LapDataPacket lapData,
        F1EventPacket? fastestLap,
        F1MotionPacket? motion,
        IReadOnlyDictionary<byte, uint>? bestLapMillisecondsByCar,
        F1CarTelemetryPacket? carTelemetry,
        F1CarStatusPacket? carStatus,
        IReadOnlyDictionary<byte, F1SessionHistoryPacket>? historyByCar,
        IReadOnlyList<TimeSpan>? playerLapHistory,
        DateTimeOffset sourceTimestamp,
        out SessionSnapshot? snapshot) =>
        TryCreateSnapshot(session, participants, lapData, fastestLap, motion,
            bestLapMillisecondsByCar, carTelemetry, carStatus, historyByCar,
            playerLapHistory, null, sourceTimestamp, out snapshot);

    /// <summary>Full mapping including the Car Setups packet (player setup only).</summary>
    public static bool TryCreateSnapshot(
        F1SessionPacket session,
        F1ParticipantsPacket participants,
        F1LapDataPacket lapData,
        F1EventPacket? fastestLap,
        F1MotionPacket? motion,
        IReadOnlyDictionary<byte, uint>? bestLapMillisecondsByCar,
        F1CarTelemetryPacket? carTelemetry,
        F1CarStatusPacket? carStatus,
        IReadOnlyDictionary<byte, F1SessionHistoryPacket>? historyByCar,
        IReadOnlyList<TimeSpan>? playerLapHistory,
        F1CarSetupsPacket? carSetups,
        DateTimeOffset sourceTimestamp,
        out SessionSnapshot? snapshot) =>
        TryCreateSnapshot(session, participants, lapData, fastestLap, motion,
            bestLapMillisecondsByCar, carTelemetry, carStatus, historyByCar,
            playerLapHistory, carSetups, null, sourceTimestamp, out snapshot);

    /// <summary>Full mapping including Car Damage (tyre wear).</summary>
    public static bool TryCreateSnapshot(
        F1SessionPacket session,
        F1ParticipantsPacket participants,
        F1LapDataPacket lapData,
        F1EventPacket? fastestLap,
        F1MotionPacket? motion,
        IReadOnlyDictionary<byte, uint>? bestLapMillisecondsByCar,
        F1CarTelemetryPacket? carTelemetry,
        F1CarStatusPacket? carStatus,
        IReadOnlyDictionary<byte, F1SessionHistoryPacket>? historyByCar,
        IReadOnlyList<TimeSpan>? playerLapHistory,
        F1CarSetupsPacket? carSetups,
        F1CarDamagePacket? carDamage,
        DateTimeOffset sourceTimestamp,
        out SessionSnapshot? snapshot)
    {
        ArgumentNullException.ThrowIfNull(session);
        ArgumentNullException.ThrowIfNull(participants);
        ArgumentNullException.ThrowIfNull(lapData);
        snapshot = null;

        var header = session.Header;
        if (header.SessionUid != participants.Header.SessionUid ||
            header.SessionUid != lapData.Header.SessionUid ||
            header.PacketFormat != participants.Header.PacketFormat ||
            header.PacketFormat != lapData.Header.PacketFormat ||
            (motion is not null &&
             (motion.Header.SessionUid != header.SessionUid ||
              motion.Header.PacketFormat != header.PacketFormat)) ||
            participants.NumberOfActiveCars == 0 ||
            session.TrackLengthMeters == 0)
            return false;

        var activeParticipants = participants.Participants
            .Where(p => !string.IsNullOrWhiteSpace(p.Name))
            .ToArray();

        if (activeParticipants.Length != participants.NumberOfActiveCars)
            return false;

        bool Matches(F1PacketHeader extra) =>
            extra.SessionUid == header.SessionUid && extra.PacketFormat == header.PacketFormat;
        var telemetryCars = carTelemetry is not null && Matches(carTelemetry.Header)
            ? carTelemetry.Cars : null;
        var statusCars = carStatus is not null && Matches(carStatus.Header)
            ? carStatus.Cars : null;
        var damageCars = carDamage is not null && Matches(carDamage.Header)
            ? carDamage.Cars : null;

        // In practice/qualifying the game sends LapData deltas as the
        // 65535/255 sentinel (no race leader exists yet), so both columns
        // would stay empty all session. There the meaningful gap is best-lap
        // based, from Session History: leader gap = best lap minus the
        // leader's best, interval = best lap minus the car ahead's best.
        // Only derived when the native delta is absent, both best laps are
        // known and the difference is not negative; never invented.
        var phase = MapSessionPhase(session.SessionType, header.PacketFormat);
        uint? BestLapOf(byte carIndex) =>
            bestLapMillisecondsByCar is not null &&
            bestLapMillisecondsByCar.TryGetValue(carIndex, out var best) &&
            best is >= 20_000 and <= 600_000
                ? best
                : null;
        var bestByPosition = activeParticipants
            .Select(participant => (Participant: participant, Lap: lapData.Cars[participant.Index]))
            .Where(item => item.Lap.CarPosition > 0)
            .OrderBy(item => item.Lap.CarPosition)
            .Select(item => BestLapOf(item.Participant.Index))
            .ToArray();

        var cars = new List<CarTelemetry>(activeParticipants.Length);
        foreach (var participant in activeParticipants)
        {
            if (participant.Index >= lapData.Cars.Count)
                return false;

            var lap = lapData.Cars[participant.Index];
            TelemetryPosition? position = null;
            if (float.IsFinite(lap.LapDistanceMeters) &&
                lap.LapDistanceMeters >= 0 &&
                lap.LapDistanceMeters <= session.TrackLengthMeters)
            {
                var progress = lap.LapDistanceMeters / session.TrackLengthMeters;
                position = new TelemetryPosition(PositionKind.TrackProgress,
                    null, null, null, progress, null, "F1-lap-distance");
            }

            // Both deltas are native in LapData: to the race leader and to the
            // car in front. The leader has no car ahead, so its interval stays
            // empty instead of showing a misleading 0.000.
            // Native deltas are only meaningful in a race. In practice and
            // qualifying the game sends 0 or garbage minutes parts there
            // (seen live: +0.000 for the whole field and +15163 s for two
            // cars), so those phases derive gaps from best laps below and
            // never trust the native fields.
            var racePhase = phase == SessionPhase.Race;
            GapMeasurement? leaderGap = racePhase &&
                    lap.DeltaToLeaderMilliseconds is int delta && delta is >= 0 and <= 600_000
                ? new GapMeasurement(delta / 1000.0, GapKind.TimeToLeader, GapUnit.Seconds)
                : null;
            GapMeasurement? intervalGap = racePhase && lap.CarPosition > 1 &&
                    lap.DeltaToCarAheadMilliseconds is int deltaAhead &&
                    deltaAhead is >= 0 and <= 600_000
                ? new GapMeasurement(deltaAhead / 1000.0, GapKind.TimeToCarAhead, GapUnit.Seconds)
                : null;

            var bestLapMilliseconds = BestLapOf(participant.Index);
            if (phase is SessionPhase.Practice or SessionPhase.Qualifying &&
                bestLapMilliseconds is uint bestLapMs &&
                lap.CarPosition >= 1 && lap.CarPosition <= bestByPosition.Length)
            {
                if (leaderGap is null && bestByPosition[0] is uint leaderBestMs &&
                    bestLapMs >= leaderBestMs && bestLapMs - leaderBestMs <= 120_000)
                {
                    leaderGap = new GapMeasurement(
                        (bestLapMs - leaderBestMs) / 1000.0, GapKind.TimeToLeader, GapUnit.Seconds);
                }

                if (intervalGap is null && lap.CarPosition > 1 &&
                    bestByPosition[lap.CarPosition - 2] is uint aheadBestMs &&
                    bestLapMs >= aheadBestMs && bestLapMs - aheadBestMs <= 120_000)
                {
                    intervalGap = new GapMeasurement(
                        (bestLapMs - aheadBestMs) / 1000.0, GapKind.TimeToCarAhead, GapUnit.Seconds);
                }
            }

            TelemetryPosition? worldPosition = null;
            double? worldX = null, worldY = null, worldZ = null;
            if (motion is not null && participant.Index < motion.Cars.Count)
            {
                var carMotion = motion.Cars[participant.Index];
                if (float.IsFinite(carMotion.WorldPositionX) &&
                    float.IsFinite(carMotion.WorldPositionY) &&
                    float.IsFinite(carMotion.WorldPositionZ) &&
                    Math.Abs(carMotion.WorldPositionX) <= 100000 &&
                    Math.Abs(carMotion.WorldPositionY) <= 100000 &&
                    Math.Abs(carMotion.WorldPositionZ) <= 100000)
                {
                    worldX = carMotion.WorldPositionX;
                    worldY = carMotion.WorldPositionY;
                    worldZ = carMotion.WorldPositionZ;
                    worldPosition = new TelemetryPosition(PositionKind.World3D,
                        worldX, worldY, worldZ, null, DistanceUnit.Meter, "F1-motion-XYZ");
                }
            }

            var (teamName, teamColourFallback) = TeamFor(participant.TeamId, header.PacketFormat);
            // Real livery colour from Participants wins; the representative
            // team colour only fills formats without livery colours (2023/2024).
            var teamColor = participant.NumberOfColours > 0 && participant.LiveryColours.Count > 0
                ? participant.LiveryColours[0].ToHex()
                : teamColourFallback;

            var telemetry = telemetryCars is not null && participant.Index < telemetryCars.Count
                ? telemetryCars[participant.Index] : null;
            var status = statusCars is not null && participant.Index < statusCars.Count
                ? statusCars[participant.Index] : null;
            var damage = damageCars is not null && participant.Index < damageCars.Count
                ? damageCars[participant.Index] : null;
            var carMotionData = motion is not null && participant.Index < motion.Cars.Count
                ? motion.Cars[participant.Index] : null;
            F1LapHistoryEntry? lastCompleted = null;
            if (historyByCar is not null &&
                historyByCar.TryGetValue(participant.Index, out var history) &&
                Matches(history.Header) && history.CompletedLaps.Count > 0)
            {
                lastCompleted = history.CompletedLaps[^1];
            }

            var sector3 = lastCompleted?.Sector3Milliseconds is int historySector3
                ? TimeSpan.FromMilliseconds(historySector3)
                : DerivedSector3(lap);

            // Best sectors of the session for every car, from its completed
            // laps in Session History (valid-sector flags already applied
            // by the parser). This is what colours the qualifying tower
            // purple/green/yellow; without history they stay null.
            TimeSpan? bestSector1 = null, bestSector2 = null, bestSector3 = null;
            if (historyByCar is not null &&
                historyByCar.TryGetValue(participant.Index, out var carHistory) &&
                Matches(carHistory.Header))
            {
                foreach (var completedLap in carHistory.CompletedLaps)
                {
                    bestSector1 = MinSector(bestSector1, completedLap.Sector1Milliseconds);
                    bestSector2 = MinSector(bestSector2, completedLap.Sector2Milliseconds);
                    bestSector3 = MinSector(bestSector3, completedLap.Sector3Milliseconds);
                }
            }

            var driverId = $"f1-driver:{participant.DriverId}:{participant.NetworkId}";
            cars.Add(new CarTelemetry(
                new DriverIdentity(
                    driverId,
                    participant.Name,
                    null,
                    null,
                    teamName,
                    FormulaName(session.Formula)),
                lap.CarPosition > 0 ? lap.CarPosition : null,
                null,
                lap.CurrentLapNumber > 0 ? lap.CurrentLapNumber - 1 : 0,
                ToLapTime(lap.LastLapTimeMilliseconds),
                bestLapMilliseconds is uint bestMs
                    ? TimeSpan.FromMilliseconds(bestMs)
                    : fastestLap?.EventCode == "FTLP" && fastestLap.VehicleIndex == participant.Index && fastestLap.LapTimeSeconds is > 0
                        ? TimeSpan.FromSeconds(fastestLap.LapTimeSeconds.Value)
                        : null,
                leaderGap is null ? null : TimeSpan.FromSeconds(leaderGap.Value),
                worldX,
                worldY,
                worldZ,
                teamColor)
            {
                ParticipantId = $"f1-car:{participant.Index}",
                RaceNumber = participant.RaceNumber,
                IsPlayer = participant.Index == header.PlayerCarIndex,
                Position = position,
                Gap = leaderGap,
                LeaderGap = leaderGap,
                IntervalGap = intervalGap,
                WorldPosition = worldPosition,
                LapProgress = position?.Progress,
                CurrentSector = lap.Sector <= 2 ? lap.Sector + 1 : null,
                Sector1Time = lap.Sector1Milliseconds is int sector1
                    ? TimeSpan.FromMilliseconds(sector1) : null,
                Sector2Time = lap.Sector2Milliseconds is int sector2
                    ? TimeSpan.FromMilliseconds(sector2) : null,
                Sector3Time = sector3,
                SpeedKmh = telemetry?.SpeedKmh,
                Throttle = Pedal(telemetry?.Throttle),
                Brake = Pedal(telemetry?.Brake),
                Gear = telemetry is not null && telemetry.Gear is >= -1 and <= 8
                    ? telemetry.Gear : null,
                DrsActive = telemetry is null ? null : telemetry.Drs != 0,
                TyreCompound = status is null ? null : CompoundName(status.VisualTyreCompound),
                TyreAgeLaps = status?.TyresAgeLaps,
                TyrePressuresBar = PressuresBar(telemetry),
                BestSector1Time = bestSector1,
                BestSector2Time = bestSector2,
                BestSector3Time = bestSector3,
                PitStops = lap.NumPitStops,
                FuelInTankKg = FiniteOrNull(status?.FuelInTank),
                FuelRemainingLaps = FiniteOrNull(status?.FuelRemainingLaps),
                FrontBrakeBiasPercent = status is { FrontBrakeBias: > 0 } ? status.FrontBrakeBias : null,
                Steering = telemetry is null ? null : telemetry.Steering,
                GForceLateral = SignedFiniteOrNull(carMotionData?.GForceLateral),
                GForceLongitudinal = SignedFiniteOrNull(carMotionData?.GForceLongitudinal),
                GForceVertical = SignedFiniteOrNull(carMotionData?.GForceVertical),
                TyreSurfaceTempsC = TempsOrNull(telemetry?.TyreSurfaceTempsC),
                TyreInnerTempsC = TempsOrNull(telemetry?.TyreInnerTempsC),
                BrakeTempsC = TempsOrNull(telemetry?.BrakeTempsC),
                TyreWearPercent = WearOrNull(damage)
            });
        }

        var (timeRemaining, elapsed) = SessionTimes(session);
        snapshot = new SessionSnapshot("f1", F1TrackNames.NameFor(session.TrackId), null, sourceTimestamp, cars)
        {
            SessionId = $"{header.PacketFormat}:{header.SessionUid:X16}",
            TrackId = session.TrackId >= 0 ? session.TrackId.ToString() : null,
            Phase = phase,
            TotalLaps = session.TotalLaps > 0 ? session.TotalLaps : null,
            SessionTimeRemaining = timeRemaining,
            SessionElapsed = elapsed,
            PlayerLapHistory = playerLapHistory ?? Array.Empty<TimeSpan>(),
            PlayerSetup = PlayerSetupOf(carSetups, header),
            SessionDetail = SessionDetailName(session.SessionType, header.PacketFormat),
            TrackLengthMeters = session.TrackLengthMeters,
            WeatherLabel = WeatherName(session.Weather),
            TrackTemperatureC = session.TrackTemperature,
            AirTemperatureC = session.AirTemperature,
            FlagLabel = FlagName(session),
            PacketFormat = header.PacketFormat,
            LapHistoryByParticipant = LapHistoryOf(historyByCar)
        };
        return true;
    }

    /// <summary>Completed laps per participant from Session History, with stint compound when known.</summary>
    private static IReadOnlyDictionary<string, IReadOnlyList<LapRecord>> LapHistoryOf(
        IReadOnlyDictionary<byte, F1SessionHistoryPacket>? historyByCar)
    {
        var result = new Dictionary<string, IReadOnlyList<LapRecord>>();
        if (historyByCar is null)
            return result;
        foreach (var (carIndex, history) in historyByCar)
        {
            var laps = new List<LapRecord>(history.CompletedLaps.Count);
            for (var i = 0; i < history.CompletedLaps.Count; i++)
            {
                var lap = history.CompletedLaps[i];
                var lapNumber = i + 1;
                string? compound = null;
                foreach (var stint in history.TyreStints)
                {
                    if (stint.EndLap == 255 || lapNumber <= stint.EndLap)
                    {
                        compound = CompoundName(stint.VisualCompound);
                        break;
                    }
                }

                laps.Add(new LapRecord(
                    lapNumber,
                    TimeSpan.FromMilliseconds(lap.LapTimeMilliseconds),
                    lap.Sector1Milliseconds is int s1 ? TimeSpan.FromMilliseconds(s1) : null,
                    lap.Sector2Milliseconds is int s2 ? TimeSpan.FromMilliseconds(s2) : null,
                    lap.Sector3Milliseconds is int s3 ? TimeSpan.FromMilliseconds(s3) : null,
                    (lap.LapValidBitFlags & 0x01) != 0,
                    compound));
            }

            if (laps.Count > 0)
                result[$"f1-car:{carIndex}"] = laps;
        }

        return result;
    }

    /// <summary>Spanish rendering of one Event packet for history and the engineer.</summary>
    public static SessionEventRecord ToSessionEvent(F1EventPacket packet, Func<byte, string?>? nameOf = null)
    {
        string Name(byte? index) => index is byte i ? nameOf?.Invoke(i) ?? $"coche {i}" : "—";
        var (label, detail) = packet.EventCode switch
        {
            "SSTA" => ("Sesión iniciada", (string?)null),
            "SEND" => ("Sesión finalizada", null),
            "FTLP" => ("Vuelta rápida", $"{Name(packet.VehicleIndex)}" +
                (packet.LapTimeSeconds is float lap ? $" · {lap:0.000} s" : string.Empty)),
            "RTMT" => ("Abandono", $"{Name(packet.VehicleIndex)} · {RetirementReason(packet.Reason)}"),
            "DRSE" => ("DRS activado", null),
            "DRSD" => ("DRS desactivado", packet.Reason switch
            {
                0 => "pista mojada", 1 => "safety car", 2 => "bandera roja",
                3 => "vuelta mínima no alcanzada", _ => null
            }),
            "TMPT" => ("Compañero en boxes", Name(packet.VehicleIndex)),
            "CHQF" => ("Bandera a cuadros", null),
            "RCWN" => ("Ganador", Name(packet.VehicleIndex)),
            "PENA" => ("Penalización", $"{Name(packet.VehicleIndex)}" +
                (packet.PenaltyTimeSeconds is byte seconds && seconds > 0 ? $" · +{seconds} s" : string.Empty) +
                (packet.LapNumber is byte lapNumber ? $" · vuelta {lapNumber}" : string.Empty)),
            "SPTP" => ("Speed trap", $"{Name(packet.VehicleIndex)}" +
                (packet.SpeedKmh is float speed ? $" · {speed:0} km/h" : string.Empty)),
            "STLG" => ("Semáforo de salida", packet.NumLights is byte lights ? $"{lights} luces" : null),
            "LGOT" => ("Salida", null),
            "DTSV" => ("Drive through cumplido", Name(packet.VehicleIndex)),
            "SGSV" => ("Stop and go cumplido", $"{Name(packet.VehicleIndex)}" +
                (packet.StopTimeSeconds is float stop ? $" · {stop:0.0} s" : string.Empty)),
            "FLBK" => ("Flashback", null),
            "RDFL" => ("Bandera roja", null),
            "OVTK" => ("Adelantamiento", $"{Name(packet.VehicleIndex)} a {Name(packet.OtherVehicleIndex)}"),
            "SCAR" => (packet.SafetyCarType switch
            {
                1 => "Safety car", 2 => "Safety car virtual", 3 => "Vuelta de formación",
                _ => "Safety car"
            }, packet.SafetyCarEventType switch
            {
                0 => "desplegado", 1 => "volviendo", 2 => "retirado", 3 => "se reanuda la carrera",
                _ => null
            }),
            "COLL" => ("Colisión", $"{Name(packet.VehicleIndex)} y {Name(packet.OtherVehicleIndex)}"),
            "BUTN" => ("Botones", null),
            _ => ($"Evento {packet.EventCode}", null)
        };
        return new SessionEventRecord(
            packet.EventCode, label, detail,
            float.IsFinite(packet.Header.SessionTime) ? packet.Header.SessionTime : null,
            packet.VehicleIndex, packet.LapNumber);
    }

    private static string RetirementReason(byte? reason) => reason switch
    {
        1 => "retirado", 2 => "finalizado", 3 => "daño terminal", 4 => "inactivo",
        5 => "vueltas insuficientes", 6 => "bandera negra", 7 => "bandera roja",
        8 => "fallo mecánico", 9 => "sesión saltada", 10 => "sesión simulada",
        _ => "motivo desconocido"
    };

    /// <summary>Official final classification rows, ordered by position, empty slots dropped.</summary>
    public static IReadOnlyList<FinalClassificationEntry> ToFinalClassification(
        F1FinalClassificationPacket packet)
    {
        var entries = new List<FinalClassificationEntry>();
        foreach (var car in packet.Cars)
        {
            if (car.Position == 0 || car.Position > packet.NumberOfCars)
                continue;
            var stints = Math.Min((int)car.NumTyreStints, 8);
            entries.Add(new FinalClassificationEntry(
                car.Index, car.Position, car.NumLaps, car.GridPosition, car.Points,
                car.NumPitStops, car.ResultStatus,
                car.ResultStatus switch
                {
                    3 => "Finalizado", 4 => "No finalizó", 5 => "Descalificado",
                    6 => "No clasificado", 7 => "Retirado", 2 => "Activo",
                    1 => "Inactivo", _ => "—"
                },
                car.BestLapTimeMilliseconds is > 0 and < uint.MaxValue
                    ? TimeSpan.FromMilliseconds(car.BestLapTimeMilliseconds) : null,
                car.TotalRaceTimeSeconds > 0 ? car.TotalRaceTimeSeconds : null,
                car.PenaltiesTimeSeconds, car.NumPenalties,
                car.TyreStintsVisual.Take(stints).Select(c => CompoundName(c) ?? "—").ToArray(),
                car.TyreStintsEndLaps.Take(stints).Select(l => (int)l).ToArray()));
        }

        return entries.OrderBy(e => e.Position).ToArray();
    }

    /// <summary>Player tyre sets; empty slots (no compound) are dropped.</summary>
    public static IReadOnlyList<TyreSetSummary> ToTyreSets(F1TyreSetsPacket packet)
    {
        var sets = new List<TyreSetSummary>();
        for (var i = 0; i < packet.Sets.Count; i++)
        {
            var set = packet.Sets[i];
            if (set.ActualCompound == 0 && set.VisualCompound == 0)
                continue;
            sets.Add(new TyreSetSummary(
                i, ActualCompoundName(set.ActualCompound), CompoundName(set.VisualCompound),
                set.WearPercent, set.Available != 0, set.LifeSpanLaps, set.UsableLifeLaps,
                set.LapDeltaMilliseconds, set.Fitted != 0 || i == packet.FittedIndex));
        }

        return sets;
    }

    private static string? ActualCompoundName(byte actualCompound) => actualCompound switch
    {
        16 => "C5", 17 => "C4", 18 => "C3", 19 => "C2", 20 => "C1", 21 => "C0",
        7 => "Intermedio", 8 => "Lluvia",
        _ => CompoundName(actualCompound)
    };

    private static string? WeatherName(byte weather) => weather switch
    {
        0 => "Despejado",
        1 => "Nubes ligeras",
        2 => "Cubierto",
        3 => "Lluvia ligera",
        4 => "Lluvia fuerte",
        5 => "Tormenta",
        _ => null
    };

    private static string? FlagName(F1SessionPacket session)
    {
        if (session.SafetyCarStatus is byte safetyCar && safetyCar != 0)
        {
            return safetyCar switch
            {
                1 => "Safety car",
                2 => "Safety car virtual",
                3 => "Vuelta de formación",
                _ => null
            };
        }

        return session.MarshalFlag switch
        {
            1 => "Bandera verde",
            2 => "Bandera azul",
            3 => "Bandera amarilla",
            4 => "Bandera roja",
            _ => null
        };
    }

    private static TimeSpan? MinSector(TimeSpan? current, int? candidateMilliseconds)
    {
        if (candidateMilliseconds is not int candidate || candidate <= 0)
            return current;
        var value = TimeSpan.FromMilliseconds(candidate);
        return current is null || value < current.Value ? value : current;
    }

    private static double? FiniteOrNull(float? value) =>
        value is float number && float.IsFinite(number) && number >= 0 ? number : null;

    private static double? SignedFiniteOrNull(float? value) =>
        value is float number && float.IsFinite(number) && Math.Abs(number) <= 20 ? number : null;

    // Temperatures arrive in wire order RL, RR, FL, FR; domain is FL, FR,
    // RL, RR. An all-zero set means "not reported" (inactive car).
    private static IReadOnlyList<double>? TempsOrNull(IReadOnlyList<int>? temps)
    {
        if (temps is null || temps.Count != 4)
            return null;
        var any = false;
        foreach (var value in temps)
        {
            if (value < 0 || value > 1500)
                return null;
            any |= value > 0;
        }

        return any
            ? new double[] { temps[2], temps[3], temps[0], temps[1] }
            : null;
    }

    private static IReadOnlyList<double>? WearOrNull(F1CarDamageData? damage)
    {
        if (damage is null || damage.TyreWearPercent.Count != 4)
            return null;
        var wear = damage.TyreWearPercent;
        foreach (var value in wear)
        {
            if (!float.IsFinite(value) || value < 0 || value > 100)
                return null;
        }

        // Wire order RL, RR, FL, FR -> domain FL, FR, RL, RR.
        return new double[] { wear[2], wear[3], wear[0], wear[1] };
    }

    // Only the player's setup is exposed: the game blanks other players'
    // setups in multiplayer, so rival values are not reliable truth. A
    // non-finite or all-zero setup means "not reported yet" and stays null
    // instead of showing a fake garage sheet.
    private static CarSetup? PlayerSetupOf(F1CarSetupsPacket? carSetups, F1PacketHeader header)
    {
        if (carSetups is null ||
            carSetups.Header.SessionUid != header.SessionUid ||
            carSetups.Header.PacketFormat != header.PacketFormat ||
            header.PlayerCarIndex >= carSetups.Cars.Count)
            return null;
        var setup = carSetups.Cars[header.PlayerCarIndex];
        var psi = setup.TyrePressuresPsi;
        if (psi.Count != 4)
            return null;
        foreach (var value in psi)
        {
            if (!float.IsFinite(value) || value <= 0 || value > 60)
                return null;
        }

        if (!float.IsFinite(setup.FrontCamber) || !float.IsFinite(setup.RearCamber) ||
            !float.IsFinite(setup.FrontToe) || !float.IsFinite(setup.RearToe) ||
            !float.IsFinite(setup.FuelLoad) || setup.FuelLoad < 0)
            return null;

        return new CarSetup(
            setup.FrontWing, setup.RearWing, setup.OnThrottle, setup.OffThrottle,
            setup.FrontCamber, setup.RearCamber, setup.FrontToe, setup.RearToe,
            setup.FrontSuspension, setup.RearSuspension,
            setup.FrontAntiRollBar, setup.RearAntiRollBar,
            setup.FrontSuspensionHeight, setup.RearSuspensionHeight,
            setup.BrakePressure, setup.BrakeBias, setup.EngineBraking,
            // Wire order RL, RR, FL, FR -> domain FL, FR, RL, RR.
            new double[] { psi[2], psi[3], psi[0], psi[1] },
            setup.Ballast, setup.FuelLoad)
        {
            NextFrontWing = float.IsFinite(carSetups.NextFrontWingValue)
                ? carSetups.NextFrontWingValue
                : null
        };
    }

    // Fine session detail from the session-type appendix. Sprint shootout
    // (10-14 from 2024) is qualifying for layout purposes but labelled as
    // sprint so the engineer never calls it Q1/Q2/Q3.
    private static string? SessionDetailName(byte sessionType, ushort packetFormat) =>
        sessionType switch
        {
            1 => "Práctica 1",
            2 => "Práctica 2",
            3 => "Práctica 3",
            4 => "Práctica corta",
            5 => "Q1",
            6 => "Q2",
            7 => "Q3",
            8 => "Clasificación corta",
            9 => "Clasificación a una vuelta",
            10 or 11 or 12 or 13 or 14 when packetFormat != 2023 => "Clasificación sprint",
            15 or 16 or 17 when packetFormat != 2023 => "Carrera",
            10 or 11 or 12 when packetFormat == 2023 => "Carrera",
            18 when packetFormat != 2023 => "Contrarreloj",
            13 when packetFormat == 2023 => "Contrarreloj",
            _ => null
        };

    private static (TimeSpan? Remaining, TimeSpan? Elapsed) SessionTimes(F1SessionPacket session)
    {
        // Both fields are uint16 seconds. A zero duration means the session
        // is not time-limited (or not started): elapsed is then unknowable,
        // and a zero time-left only means "expired" when a duration exists.
        if (session.SessionTimeLeftSeconds is not ushort left)
            return (null, null);
        if (session.SessionDurationSeconds is not ushort duration || duration == 0)
            return (left > 0 ? TimeSpan.FromSeconds(left) : null, null);
        var remaining = TimeSpan.FromSeconds(left);
        var elapsed = left <= duration ? TimeSpan.FromSeconds(duration - left) : (TimeSpan?)null;
        return (remaining, elapsed);
    }

    private static TimeSpan? DerivedSector3(F1LapData lap)
    {
        // Only in sector 1 (wire sector 0) can non-zero sector1/2 values
        // belong to the lap that just finished; later in the lap they are
        // the current lap's and subtracting them from the last lap time
        // would fabricate a sector 3.
        if (lap.Sector != 0 ||
            lap.Sector1Milliseconds is not int sector1 ||
            lap.Sector2Milliseconds is not int sector2 ||
            lap.LastLapTimeMilliseconds is 0 or uint.MaxValue)
            return null;
        var sector3 = (long)lap.LastLapTimeMilliseconds - sector1 - sector2;
        return sector3 > 0 ? TimeSpan.FromMilliseconds(sector3) : null;
    }

    private static double? Pedal(float? value) =>
        value is float pedal && float.IsFinite(pedal)
            ? Math.Clamp(pedal, 0f, 1f)
            : null;

    private static IReadOnlyList<double>? PressuresBar(F1CarTelemetryData? telemetry)
    {
        // Wire order is RL, RR, FL, FR (spec FAQ); the domain contract is
        // FL, FR, RL, RR. Pressures are real in every format
        // 2023-2026, but an all-zero or non-finite set means "not reported"
        // (inactive car), so the whole list stays null rather than 0.00 bar.
        if (telemetry is null || telemetry.TyrePressuresPsi.Count != 4)
            return null;
        var psi = telemetry.TyrePressuresPsi;
        foreach (var value in psi)
        {
            if (!float.IsFinite(value) || value <= 0 || value > 60)
                return null;
        }

        const double psiToBar = 0.0689476;
        return new[]
        {
            psi[2] * psiToBar, // FL
            psi[3] * psiToBar, // FR
            psi[0] * psiToBar, // RL
            psi[1] * psiToBar  // RR
        };
    }

    // Visual compound (m_visualTyreCompound): 16 soft, 17 medium, 18 hard,
    // 7 inter, 8 wet in F1; F2 uses 19 super soft, 20 soft, 21 medium,
    // 22 hard, 15 wet; classic 9 dry, 10 wet. Anything else is unknown.
    private static string? CompoundName(byte visualCompound) => visualCompound switch
    {
        16 or 20 => "Blando",
        17 or 21 => "Medio",
        18 or 22 => "Duro",
        7 => "Intermedio",
        8 or 15 or 10 => "Lluvia",
        19 => "Superblando",
        9 => "Seco",
        _ => null
    };

    // Team IDs from the spec appendices. Base ids 0-9 are the current F1
    // grid (6 = AlphaTauri and 9 = Alfa Romeo in the 2023 appendix; RB and
    // Sauber from 2024 on), 185-194 are the '24 cars and 476-486 the '26
    // cars (485 Audi, 486 Cadillac, no representative colour known yet).
    // Generic/custom/F2 ids stay null instead of inventing a team.
    private static (string? Name, string? Colour) TeamFor(ushort teamId, ushort packetFormat)
    {
        var legacy2023 = packetFormat == 2023;
        return teamId switch
        {
            0 or 185 or 476 => ("Mercedes", "#27F4D2"),
            1 or 186 or 477 => ("Ferrari", "#E80020"),
            2 or 187 or 478 => ("Red Bull Racing", "#3671C6"),
            3 or 188 or 479 => ("Williams", "#64C4FF"),
            4 or 189 or 480 => ("Aston Martin", "#229971"),
            5 or 190 or 481 => ("Alpine", "#0093CC"),
            6 => legacy2023 ? ("AlphaTauri", "#5E8FAA") : ("RB", "#6692FF"),
            191 or 482 => ("RB", "#6692FF"),
            7 or 192 or 483 => ("Haas", "#B6BABD"),
            8 or 193 or 484 => ("McLaren", "#FF8000"),
            9 => legacy2023 ? ("Alfa Romeo", "#B12039") : ("Sauber", "#52E252"),
            194 => ("Sauber", "#52E252"),
            485 => ("Audi", null),
            486 => ("Cadillac", null),
            129 or 155 => ("Konnersport", null),
            142 or 154 => ("APXGP", null),
            _ => (null, null)
        };
    }

    private static TimeSpan? ToLapTime(uint milliseconds) =>
        milliseconds is > 0 and < uint.MaxValue
            ? TimeSpan.FromMilliseconds(milliseconds)
            : null;

    private static string FormulaName(byte formula) => formula switch
    {
        0 => "F1 Modern",
        1 => "F1 Classic",
        2 => "F2",
        3 => "F1 Generic",
        6 => "F1 Esports",
        8 => "F1 World",
        9 => "F1 Elimination",
        13 => "F1 26",
        _ => $"Formula {formula}"
    };

    // Session type appendix: from format 2024, 1-4 practice, 5-9 qualifying,
    // 10-14 sprint shootout, 15-17 race, 18 time trial. Format 2023 used
    // 10-12 race and 13 time trial. The previous mapping called races
    // qualifying and sprint shootouts races.
    private static SessionPhase MapSessionPhase(byte sessionType, ushort packetFormat) =>
        packetFormat == 2023
            ? sessionType switch
            {
                1 or 2 or 3 or 4 => SessionPhase.Practice,
                5 or 6 or 7 or 8 or 9 => SessionPhase.Qualifying,
                10 or 11 or 12 => SessionPhase.Race,
                13 => SessionPhase.TimeAttack,
                _ => SessionPhase.Unknown
            }
            : sessionType switch
            {
                1 or 2 or 3 or 4 => SessionPhase.Practice,
                5 or 6 or 7 or 8 or 9 or 10 or 11 or 12 or 13 or 14 => SessionPhase.Qualifying,
                15 or 16 or 17 => SessionPhase.Race,
                18 => SessionPhase.TimeAttack,
                _ => SessionPhase.Unknown
            };
}
