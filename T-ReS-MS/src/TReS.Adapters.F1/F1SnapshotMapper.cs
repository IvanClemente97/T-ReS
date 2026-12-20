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
        F1FastestLapEventPacket? fastestLap,
        DateTimeOffset sourceTimestamp,
        out SessionSnapshot? snapshot) =>
        TryCreateSnapshot(session, participants, lapData, fastestLap, null, sourceTimestamp, out snapshot);

    public static bool TryCreateSnapshot(
        F1SessionPacket session,
        F1ParticipantsPacket participants,
        F1LapDataPacket lapData,
        F1FastestLapEventPacket? fastestLap,
        F1MotionPacket? motion,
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
            GapMeasurement? leaderGap = lap.DeltaToLeaderMilliseconds is int delta && delta >= 0
                ? new GapMeasurement(delta / 1000.0, GapKind.TimeToLeader, GapUnit.Seconds)
                : null;
            GapMeasurement? intervalGap = lap.CarPosition > 1 &&
                    lap.DeltaToCarAheadMilliseconds is int deltaAhead && deltaAhead >= 0
                ? new GapMeasurement(deltaAhead / 1000.0, GapKind.TimeToCarAhead, GapUnit.Seconds)
                : null;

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

            var teamColor = participant.NumberOfColours > 0 && participant.LiveryColours.Count > 0
                ? participant.LiveryColours[0].ToHex()
                : null;

            var driverId = $"f1-driver:{participant.DriverId}:{participant.NetworkId}";
            cars.Add(new CarTelemetry(
                new DriverIdentity(
                    driverId,
                    participant.Name,
                    null,
                    null,
                    null,
                    FormulaName(session.Formula)),
                lap.CarPosition > 0 ? lap.CarPosition : null,
                null,
                lap.CurrentLapNumber > 0 ? lap.CurrentLapNumber - 1 : 0,
                ToLapTime(lap.LastLapTimeMilliseconds),
                fastestLap?.EventCode == "FTLP" && fastestLap.VehicleIndex == participant.Index && fastestLap.LapTimeSeconds is > 0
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
                LapProgress = position?.Progress
            });
        }

        snapshot = new SessionSnapshot("f1", F1TrackNames.NameFor(session.TrackId), null, sourceTimestamp, cars)
        {
            SessionId = $"{header.PacketFormat}:{header.SessionUid:X16}",
            TrackId = session.TrackId >= 0 ? session.TrackId.ToString() : null,
            Phase = MapSessionPhase(session.SessionType)
        };
        return true;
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

    private static SessionPhase MapSessionPhase(byte sessionType) => sessionType switch
    {
        1 or 2 or 3 or 4 => SessionPhase.Practice,
        5 or 6 or 7 or 8 or 9 or 13 or 14 or 15 or 16 or 17 => SessionPhase.Qualifying,
        10 or 11 or 18 or 19 => SessionPhase.Race,
        12 => SessionPhase.TimeAttack,
        _ => SessionPhase.Unknown
    };
}
