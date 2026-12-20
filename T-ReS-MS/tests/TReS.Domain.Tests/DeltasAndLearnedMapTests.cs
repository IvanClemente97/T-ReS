using System;
using System.IO;
using System.Linq;
using TReS.Adapters.F1;
using TReS.Adapters.LMU;
using TReS.Domain;
using TReS.TrackData;
using Xunit;

namespace TReS.Domain.Tests;

public sealed class DeltasAndLearnedMapTests
{
    private static F1PacketHeader Header(byte packetId, ushort format = 2025) =>
        new(format, (byte)(format == 2026 ? 26 : 25), 1, 0, 1, packetId,
            123456, 12.5f, 10, 11, 0, 255);

    private static F1Participant Participant(byte index, string name) =>
        new(index, 0, (ushort)(index + 1), (ushort)(index + 11), 3,
            (byte)(44 + index), 1, name, 1, 1, 100, 1, 0,
            Array.Empty<F1Color>());

    private static F1LapData Lap(byte index, byte position, int deltaAheadMs, int deltaLeaderMs) =>
        new(index, 120000, 60000, 3500f, 10000f, deltaAheadMs, deltaLeaderMs,
            position, 4, 0, 0, 0, (byte)(index + 1), 4, 2);

    [Fact]
    public void F1_mapper_publishes_both_native_deltas_and_motion_xy()
    {
        // Session type 15 = race (2024+ appendix); native deltas are only
        // trusted in a race.
        var session = new F1SessionPacket(Header(1), 0, 30, 20, 57, 7000, 15, 26, 0);
        var participants = new F1ParticipantsPacket(Header(4), 2,
            new[] { Participant(0, "Leader"), Participant(1, "Chaser") });
        var lapData = new F1LapDataPacket(Header(2),
            new[] { Lap(0, 1, 0, 0), Lap(1, 2, 1500, 2500) });
        var motion = new F1MotionPacket(Header(0),
            new[]
            {
                new F1CarMotion(0, 100f, 5f, -200f),
                new F1CarMotion(1, 90f, 5f, -180f)
            });

        Assert.True(F1SnapshotMapper.TryCreateSnapshot(session, participants, lapData,
            null, motion, DateTimeOffset.UtcNow, out var snapshot));

        // Circuit identity comes from the session trackId, not from any
        // hard-coded geometry.
        Assert.Equal("26", snapshot!.TrackId);
        Assert.Equal("Zandvoort", snapshot.TrackName);

        var leader = snapshot.Cars.Single(car => car.OverallPosition == 1);
        Assert.Equal(0, leader.LeaderGap!.Value);
        Assert.Null(leader.IntervalGap);

        var chaser = snapshot.Cars.Single(car => car.OverallPosition == 2);
        Assert.Equal(GapKind.TimeToLeader, chaser.LeaderGap!.Kind);
        Assert.Equal(2.5, chaser.LeaderGap.Value);
        Assert.Equal(GapKind.TimeToCarAhead, chaser.IntervalGap!.Kind);
        Assert.Equal(1.5, chaser.IntervalGap.Value);
        Assert.Equal(PositionKind.World3D, chaser.WorldPosition!.Kind);
        Assert.Equal(90, chaser.WorldPosition.X);
        Assert.Equal(-180, chaser.WorldPosition.Z);
        Assert.Equal(0.5, chaser.LapProgress);
    }

    [Fact]
    public void F1_motion_nan_position_is_dropped_without_losing_snapshot()
    {
        var session = new F1SessionPacket(Header(1), 0, 30, 20, 57, 7000, 10, 7, 0);
        var participants = new F1ParticipantsPacket(Header(4), 1,
            new[] { Participant(0, "Driver") });
        var lapData = new F1LapDataPacket(Header(2), new[] { Lap(0, 1, 0, 0) });
        var motion = new F1MotionPacket(Header(0),
            new[] { new F1CarMotion(0, float.NaN, 0f, 0f) });

        Assert.True(F1SnapshotMapper.TryCreateSnapshot(session, participants, lapData,
            null, motion, DateTimeOffset.UtcNow, out var snapshot));
        Assert.Equal("Silverstone", snapshot!.TrackName);
        Assert.Null(Assert.Single(snapshot.Cars).WorldPosition);
    }

    [Theory]
    [InlineData(2025, 22)]
    [InlineData(2026, 24)]
    public void F1_motion_packet_parses_world_positions_for_all_slots(int format, int maxCars)
    {
        var packet = BuildMotionPacket((ushort)format, maxCars);

        // Official sizes: 1349 B in 2025 (22 x 60 B), 1325 B in 2026 (24 x 54 B,
        // g-forces became quantised int16). Assuming 60 B in 2026 rejected
        // every real Motion packet and left the map as a straight band.
        Assert.Equal(format == 2026 ? 1325 : 1349, packet.Length);
        Assert.True(F1UdpPacketParser.TryParse(packet, out var parsed));
        var motion = Assert.IsType<F1MotionPacket>(parsed);
        Assert.Equal(maxCars, motion.Cars.Count);
        Assert.Equal(123.5f, motion.Cars[1].WorldPositionX);
        Assert.Equal(-45.25f, motion.Cars[1].WorldPositionZ);

        // Truncated motion must be rejected, not crash reception.
        Assert.False(F1UdpPacketParser.TryParse(packet[..100], out _));
    }

    [Fact]
    public void Interval_is_derived_only_when_semantically_valid()
    {
        var cars = new[]
        {
            Car(1, leaderGap: 0, completedLaps: 5),
            Car(2, leaderGap: 2.5, completedLaps: 5),
            Car(3, leaderGap: 4.0, completedLaps: 5),
            Car(4, leaderGap: 90, completedLaps: 4), // lapped: no derivation
            Car(5, leaderGap: 80, completedLaps: 4)  // negative difference vs ahead
        };

        var derived = GapDerivation.DeriveIntervals(cars);

        Assert.Null(derived[0].IntervalGap);
        Assert.Equal(2.5, derived[1].IntervalGap!.Value);
        Assert.Equal(1.5, derived[2].IntervalGap!.Value);
        Assert.Null(derived[3].IntervalGap);
        Assert.Null(derived[4].IntervalGap);
    }

    [Fact]
    public void Lmu_mapper_derives_interval_from_native_leader_gap()
    {
        var session = new LmuSessionInfo("Spa", 2, 7004, 100, 3600, 10, 5);
        var assembly = new LmuScoringAssembly(1, 2, new[]
        {
            new LmuScoringVehicle(1, "A", "Car", "Hypercar", 1, 5, 115, 116, 0, 0, 1000, 1, 2, 3),
            new LmuScoringVehicle(2, "B", "Car", "Hypercar", 2, 5, 116, 117, 3.25, 0, 900, 4, 5, 6)
        });

        Assert.True(LmuSnapshotMapper.TryCreateSnapshot(
            session, assembly, DateTimeOffset.UtcNow, out var snapshot));

        Assert.Equal("Spa", snapshot!.TrackId);
        var second = snapshot.Cars.Single(car => car.OverallPosition == 2);
        Assert.Equal(3.25, second.LeaderGap!.Value);
        Assert.Equal(3.25, second.IntervalGap!.Value);
    }

    [Fact]
    public void Learned_outlines_are_keyed_by_circuit_and_do_not_cross()
    {
        var directory = Directory.CreateDirectory(
            Path.Combine(Path.GetTempPath(), $"tres-outline-{Guid.NewGuid():N}")).FullName;
        try
        {
            var recorder = new TrackOutlineRecorder();
            var circuitA = new TrackIdentity("f1", "26", null, "Zandvoort");
            var circuitB = new TrackIdentity("f1", "7", null, "Silverstone");

            var stateA = DriveLap(recorder, circuitA, centerX: 0, centerY: 0, radius: 500);
            Assert.True(stateA.IsClosed);
            Assert.True(stateA.Coverage >= 0.97);
            LearnedTrackOutlineStore.Save(directory, circuitA, stateA.Points);

            // Changing circuit resets learning instead of mixing outlines.
            var firstB = recorder.Observe(circuitB, "f1-car:0",
                new TrackCoordinate(10000, 10000), 0, 0);
            Assert.NotNull(firstB);
            Assert.Single(firstB!.Points);
            Assert.False(firstB.IsClosed);

            var stateB = DriveLap(recorder, circuitB, centerX: 10000, centerY: 10000, radius: 900);
            Assert.True(stateB.IsClosed);
            LearnedTrackOutlineStore.Save(directory, circuitB, stateB.Points);

            Assert.NotEqual(
                LearnedTrackOutlineStore.FileNameFor(circuitA),
                LearnedTrackOutlineStore.FileNameFor(circuitB));

            var catalog = TrackDefinitionCatalog.Load(directory);
            Assert.Equal(2, catalog.Count);
            Assert.Empty(catalog.LoadErrors);

            Assert.True(catalog.TryGet("f1", "26", "Zandvoort", null, out var loadedA));
            Assert.True(catalog.TryGet("f1", "7", "Silverstone", null, out var loadedB));
            Assert.All(loadedA!.Centerline, point =>
                Assert.True(Math.Abs(point.X) <= 501 && Math.Abs(point.Y) <= 501));
            Assert.All(loadedB!.Centerline, point =>
                Assert.True(point.X >= 9099 && point.Y >= 9099));
            Assert.NotNull(loadedA.Calibration);
            Assert.True(TrackMapTransform.TryCreate(loadedA.Calibration!, out var transform));
            Assert.True(transform!.TryProject(123, 0, -456, out var projected));
            Assert.Equal(123, projected.X, precision: 6);
            Assert.Equal(-456, projected.Y, precision: 6);

            // A different layout of the same circuit must not reuse the outline.
            Assert.False(catalog.TryGet("f1", "26", "Zandvoort", "Reverse", out _));

            // Unknown identity is never learned or persisted.
            var unknown = new TrackIdentity("f1", null, null, null);
            Assert.False(unknown.IsKnown);
            Assert.Null(recorder.Observe(unknown, "f1-car:0", new TrackCoordinate(0, 0), 0, 0));
            Assert.Throws<ArgumentException>(() =>
                LearnedTrackOutlineStore.Save(directory, unknown, stateA.Points));
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    private static TrackOutlineState DriveLap(
        TrackOutlineRecorder recorder,
        TrackIdentity identity,
        double centerX,
        double centerY,
        double radius)
    {
        TrackOutlineState? state = null;
        const int steps = 720;
        for (var step = 0; step <= steps; step++)
        {
            var fraction = step / (double)steps;
            var angle = fraction * 2 * Math.PI;
            var point = new TrackCoordinate(
                centerX + (Math.Cos(angle) * radius),
                centerY + (Math.Sin(angle) * radius));
            var progress = fraction >= 1 ? 0 : fraction;
            var completedLaps = fraction >= 1 ? 1 : 0;
            state = recorder.Observe(identity, "f1-car:0", point, progress, completedLaps);
        }

        return state!;
    }

    private static CarTelemetry Car(int position, double leaderGap, int completedLaps) =>
        new(
            new DriverIdentity($"driver-{position}", $"Driver {position}", null, null, null, null),
            position, null, completedLaps, null, null, null, null, null, null, null)
        {
            ParticipantId = $"car-{position}",
            LeaderGap = new GapMeasurement(leaderGap, GapKind.TimeToLeader, GapUnit.Seconds)
        };

    private static byte[] BuildMotionPacket(ushort format, int maxCars)
    {
        using var stream = new MemoryStream();
        using var writer = new BinaryWriter(stream);
        writer.Write(format);
        writer.Write((byte)(format == 2026 ? 26 : 25));
        writer.Write((byte)1);
        writer.Write((byte)0);
        writer.Write((byte)1); // packet version
        writer.Write((byte)0); // packet id: Motion
        writer.Write((ulong)123456);
        writer.Write(12.5f);
        writer.Write((uint)10);
        writer.Write((uint)11);
        writer.Write((byte)0);
        writer.Write((byte)255);
        for (var i = 0; i < maxCars; i++)
        {
            writer.Write(i == 1 ? 123.5f : i * 10f); // world X
            writer.Write(5f);                          // world Y
            writer.Write(i == 1 ? -45.25f : i * -10f); // world Z
            writer.Write(new byte[format == 2026 ? 42 : 48]); // rest of stride: 54 B in 2026, 60 B before
        }

        writer.Flush();
        return stream.ToArray();
    }
}
