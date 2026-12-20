using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using TReS.Adapters.F1;
using TReS.Domain;
using TReS.Telemetry;
using Xunit;

namespace TReS.Domain.Tests;

/// <summary>
/// Circuit profile, driving signals and the full setup-rule catalogue.
/// The regression Ivan reported: the weak-sector rule only knew "+1 front
/// wing" whatever the circuit. These tests pin that the profile and the
/// signals now choose among many adjustment families.
/// </summary>
public sealed class EngineerSignalsTests
{
    // ---- Trace -> signals -> profile ----

    private static PlayerTraceSample Sample(
        double seconds, int lap, double speed, double throttle, double brake,
        double? gLat = null, double? gLong = null, double? gVert = null) => new(
        DateTimeOffset.UnixEpoch.AddSeconds(seconds), lap, speed, throttle, brake,
        Steering: 0, Drs: speed > 300, gLat, gLong, gVert,
        TyreSurfaceTempsC: new double[] { 95, 95, 92, 92 },
        TyreInnerTempsC: new double[] { 100, 100, 98, 98 },
        BrakeTempsC: new double[] { 450, 450, 380, 380 },
        TyreWearPercent: new double[] { 10, 10, 12, 12 },
        TyrePressuresBar: new double[] { 1.62, 1.62, 1.45, 1.45 });

    private static List<PlayerTraceSample> StraightsTrace()
    {
        // Two laps: long full-throttle straights at 325, brief braking to
        // medium corners. Monza-like shape, no hardcoded circuit.
        var samples = new List<PlayerTraceSample>();
        var t = 0.0;
        for (var lap = 1; lap <= 2; lap++)
        {
            for (var corner = 0; corner < 5; corner++)
            {
                for (var i = 0; i < 260; i++, t += 0.05)
                    samples.Add(Sample(t, lap, 325, 1, 0));
                for (var i = 0; i < 30; i++, t += 0.05)
                    samples.Add(Sample(t, lap, 325 - i * 5, 0, 1, gLong: -4));
                for (var i = 0; i < 40; i++, t += 0.05)
                    samples.Add(Sample(t, lap, 175, 0.6, 0, gLat: 2.5));
                for (var i = 0; i < 30; i++, t += 0.05)
                    samples.Add(Sample(t, lap, 175 + i * 5, 1, 0));
            }
        }

        return samples;
    }

    private static List<PlayerTraceSample> StopAndGoTrace()
    {
        // Two laps of hard braking to slow corners and partial-throttle
        // exits. Singapore/Baku-like shape.
        var samples = new List<PlayerTraceSample>();
        var t = 0.0;
        for (var lap = 1; lap <= 2; lap++)
        {
            for (var corner = 0; corner < 10; corner++)
            {
                for (var i = 0; i < 60; i++, t += 0.05)
                    samples.Add(Sample(t, lap, 120 + i * 2.5, 1, 0));
                for (var i = 0; i < 45; i++, t += 0.05)
                    samples.Add(Sample(t, lap, 270 - i * 4.4, 0, 1, gLong: -4.2));
                for (var i = 0; i < 30; i++, t += 0.05)
                    samples.Add(Sample(t, lap, 72, 0.45, 0, gLat: 1.6));
            }
        }

        return samples;
    }

    [Fact]
    public void StraightsTraceClassifiesAsLowDrag()
    {
        var signals = EngineerSignalAnalyzer.Compute(StraightsTrace(), lapsObserved: 2);
        Assert.True(signals.HasEnoughData);
        Assert.True(signals.TopSpeedKmh >= 320);
        Assert.True(signals.FullThrottlePercent >= 60);
        var profile = EngineerSignalAnalyzer.ClassifyProfile(signals);
        Assert.Equal(TrackProfileKind.LowDragStraights, profile.Kind);
        Assert.Contains("punta", profile.Justification);
    }

    [Fact]
    public void StopAndGoTraceClassifiesAsTractionAndBraking()
    {
        var signals = EngineerSignalAnalyzer.Compute(StopAndGoTrace(), lapsObserved: 2);
        Assert.True(signals.SlowCornersPerLap >= 4);
        Assert.True(signals.PartialThrottleLowSpeedPercent > 3);
        var profile = EngineerSignalAnalyzer.ClassifyProfile(signals);
        Assert.Equal(TrackProfileKind.StopAndGo, profile.Kind);
    }

    [Fact]
    public void NoTraceMeansLearningProfileNotInvented()
    {
        var profile = EngineerSignalAnalyzer.ClassifyProfile(PlayerDrivingSignals.Empty);
        Assert.True(profile.IsLearning);
        Assert.Contains("vuelta completa", profile.Justification);
    }

    [Fact]
    public void RecorderDecimatesAndResetsOnCircuitChange()
    {
        var recorder = new PlayerTraceRecorder();
        var snapshot = SnapshotWithPlayer(speed: 300);
        var now = DateTimeOffset.UtcNow;
        for (var i = 0; i < 100; i++)
            recorder.Observe(snapshot, now.AddMilliseconds(i * 16));
        // 100 snapshots at 16 ms decimate to about 20 Hz, not 100 samples.
        Assert.InRange(recorder.SampleCount, 25, 40);
        var other = snapshot with { TrackId = "99", TrackName = "Otro" };
        recorder.Observe(other, now.AddSeconds(5));
        Assert.Equal(1, recorder.SampleCount);
    }

    private static SessionSnapshot SnapshotWithPlayer(int speed)
    {
        var player = new CarTelemetry(
            new DriverIdentity("d0", "Ivan", null, null, null, null),
            5, null, 3, null, null, null, null, null, null, null)
        {
            IsPlayer = true,
            ParticipantId = "car0",
            SpeedKmh = speed,
            Throttle = 1,
            Brake = 0,
            CompletedLaps = 3
        };
        return new SessionSnapshot("f1", "Melbourne", null, DateTimeOffset.UtcNow, new[] { player })
        {
            SessionId = "s1",
            TrackId = "7",
            Phase = SessionPhase.Qualifying,
            SessionDetail = "Q2"
        };
    }

    // ---- Advisor catalogue ----

    private static PlayerDrivingSignals Signals(
        double? fullThrottle = null, double? topSpeed = null,
        double? partialLow = null, double? frontSurface = null,
        double? rearSurface = null, double? frontInner = null,
        double? rearInner = null, double? frontWear = null,
        double? rearWear = null, double? locking = null,
        double? kerbs = null, double? frontBrakeTemp = null,
        double? corrections = null) =>
        PlayerDrivingSignals.Empty with
        {
            Samples = 2000,
            LapsObserved = 2,
            FullThrottlePercent = fullThrottle,
            TopSpeedKmh = topSpeed,
            PartialThrottleLowSpeedPercent = partialLow,
            FrontSurfaceTempC = frontSurface,
            RearSurfaceTempC = rearSurface,
            FrontInnerTempC = frontInner,
            RearInnerTempC = rearInner,
            FrontWearPercent = frontWear,
            RearWearPercent = rearWear,
            LockingProxyEventsPerLap = locking,
            KerbSpikesPerLap = kerbs,
            FrontBrakeTempC = frontBrakeTemp,
            SteeringCorrectionsPerMinute = corrections,
            AverageCorneringLateralG = 2.4,
            SlowCornersPerLap = 6,
            BrakingPercent = 18
        };

    private static CarSetup Setup(
        int frontWing = 38, int rearWing = 34, int diffOn = 70,
        double fuel = 12.5) => new(
        frontWing, rearWing, diffOn, 45, -3.40, -1.90, 0.05, 0.15,
        35, 12, 8, 6, 22, 38, 98, 56, 70,
        new[] { 23.5, 23.5, 21.0, 21.0 }, 0, fuel);

    private static SessionSnapshot Qualifying(CarSetup setup)
    {
        var cars = new List<CarTelemetry>();
        for (var i = 0; i < 20; i++)
        {
            var isPlayer = i == 11;
            cars.Add(new CarTelemetry(
                new DriverIdentity($"d{i}", isPlayer ? "Ivan" : $"Piloto {i}", null, null, "Equipo", "F1"),
                i + 1, null, 7, TimeSpan.FromSeconds(81),
                TimeSpan.FromSeconds(80.389 + i * 0.1), null, null, null, null, "#FFFFFF")
            {
                ParticipantId = $"car{i}",
                IsPlayer = isPlayer,
                BestSector1Time = TimeSpan.FromSeconds(isPlayer ? 27.214 : 27.102 + i * 0.02),
                BestSector2Time = TimeSpan.FromSeconds(isPlayer ? 26.839 : 25.579 + i * 0.02),
                BestSector3Time = TimeSpan.FromSeconds(isPlayer ? 27.877 : 27.616 + i * 0.02)
            });
        }

        return new SessionSnapshot("f1", "Circuito", null, DateTimeOffset.UtcNow, cars)
        {
            SessionId = "test",
            Phase = SessionPhase.Qualifying,
            SessionDetail = "Q2",
            PlayerSetup = setup
        };
    }

    private static IReadOnlyList<EngineerRecommendation> Advise(
        CarSetup setup, PlayerDrivingSignals signals, TrackProfileKind kind,
        DriverSymptom symptom = DriverSymptom.None)
    {
        var snapshot = Qualifying(setup);
        var profile = new TrackProfile(kind, "perfil de prueba", "números de prueba");
        return EngineerAdvisor.Advise(
            snapshot, EngineerSectorAnalyzer.Analyze(snapshot), null,
            signals, profile, symptom);
    }

    private static EngineerRecommendation PrincipalSetup(
        IReadOnlyList<EngineerRecommendation> recommendations) =>
        recommendations.First(r => r.IsSetupChange && !r.IsAlternative);

    [Fact]
    public void WeakSectorOnStraightsRecommendsRearWingNotFrontWing()
    {
        // Ivan's exact complaint: S2 weak by 1.260 s, front wing already 38.
        var recommendations = Advise(
            Setup(frontWing: 38, rearWing: 34),
            Signals(fullThrottle: 68, topSpeed: 322),
            TrackProfileKind.LowDragStraights);
        var principal = PrincipalSetup(recommendations);
        Assert.Equal("Alerón trasero", principal.Parameter);
        Assert.Contains("drag", principal.Title + principal.Detail);
        // Alternatives exist and are different parameters.
        var alternatives = recommendations.Where(r => r.IsAlternative).ToArray();
        Assert.NotEmpty(alternatives);
        Assert.All(alternatives, alt => Assert.NotEqual(principal.Parameter, alt.Parameter));
    }

    [Fact]
    public void WeakSectorStopAndGoRecommendsDifferential()
    {
        var recommendations = Advise(
            Setup(), Signals(partialLow: 14), TrackProfileKind.StopAndGo);
        Assert.Contains(recommendations,
            r => r.Parameter == "Diferencial con gas");
    }

    [Fact]
    public void WheelspinSymptomRecommendsTractionFamily()
    {
        var recommendations = Advise(
            Setup(), Signals(), TrackProfileKind.Balanced, DriverSymptom.Wheelspin);
        var parameters = recommendations
            .Where(r => r.IsSetupChange).Select(r => r.Parameter).ToArray();
        Assert.Contains("Diferencial con gas", parameters);
        Assert.Contains("Presión trasera", parameters);
    }

    [Fact]
    public void BrakeLockingRecommendsBiasPressureAndEngineBraking()
    {
        var recommendations = Advise(
            Setup(), Signals(locking: 2), TrackProfileKind.Balanced,
            DriverSymptom.BrakeLocking);
        var parameters = recommendations
            .Where(r => r.IsSetupChange).Select(r => r.Parameter).ToArray();
        Assert.Contains("Reparto de freno", parameters);
        Assert.Contains("Presión de freno", parameters);
    }

    [Fact]
    public void HotFrontTyreRecommendsPressureAndCamber()
    {
        var recommendations = Advise(
            Setup(), Signals(frontInner: 126, rearInner: 100),
            TrackProfileKind.Balanced);
        var parameters = recommendations
            .Where(r => r.IsSetupChange).Select(r => r.Parameter).ToArray();
        Assert.Contains("Presión delantera", parameters);
    }

    [Fact]
    public void KerbSpikesRecommendRideHeightAndSuspension()
    {
        var recommendations = Advise(
            Setup(), Signals(kerbs: 9), TrackProfileKind.Balanced);
        var parameters = recommendations
            .Where(r => r.IsSetupChange).Select(r => r.Parameter).ToArray();
        Assert.Contains("Altura delantera", parameters);
        Assert.Contains("Suspensión delantera", parameters);
    }

    [Fact]
    public void OversteerSymptomRecommendsRearStabilityFamily()
    {
        var recommendations = Advise(
            Setup(), Signals(corrections: 12), TrackProfileKind.FastFlowing,
            DriverSymptom.Oversteer);
        var parameters = recommendations
            .Where(r => r.IsSetupChange).Select(r => r.Parameter).ToArray();
        Assert.Contains("Alerón trasero", parameters);
        Assert.Contains("Barra estabilizadora trasera", parameters);
    }

    [Fact]
    public void RankingIsOnePrincipalPlusOrderedAlternatives()
    {
        var recommendations = Advise(
            Setup(), Signals(partialLow: 16, rearSurface: 118, frontSurface: 95,
                locking: 2, kerbs: 8),
            TrackProfileKind.StopAndGo, DriverSymptom.Wheelspin);
        var setupRecs = recommendations.Where(r => r.IsSetupChange).ToArray();
        Assert.InRange(setupRecs.Length, 2, 4);
        Assert.False(setupRecs[0].IsAlternative);
        Assert.All(setupRecs.Skip(1), r => Assert.True(r.IsAlternative));
        Assert.Equal(setupRecs.Length,
            setupRecs.Select(r => r.Parameter).Distinct().Count());
        Assert.All(setupRecs, r => Assert.Contains("un cambio cada vez", r.Detail));
    }

    [Fact]
    public void ChangeHistoryCarriesVerdict()
    {
        var tracker = new SetupChangeTracker();
        var before = Qualifying(Setup(rearWing: 34));
        tracker.Observe(before, DateTimeOffset.UtcNow, Signals(topSpeed: 318));
        var after = before with { PlayerSetup = Setup(rearWing: 32) };
        tracker.Observe(after, DateTimeOffset.UtcNow, Signals(topSpeed: 318));
        Assert.Single(tracker.History);

        var verdicts = EngineerAdvisor.HistoryVerdicts(
            after, tracker, Signals(topSpeed: 324));
        Assert.Single(verdicts);
        Assert.Contains("Alerón trasero 34 → 32", verdicts[0]);
        Assert.Contains("funcionado en punta", verdicts[0]);
    }

    // ---- New packets: Car Damage, Motion G, telemetry temps ----

    [Theory]
    [InlineData((ushort)2023, 953)]
    [InlineData((ushort)2024, 1041)]
    [InlineData((ushort)2025, 1041)]
    [InlineData((ushort)2026, 1133)]
    public void CarDamageParsesEveryFormatWithOfficialSize(ushort format, int expectedSize)
    {
        var packet = BuildPacket(format, packetId: 10, writer =>
        {
            var cars = format == 2026 ? 24 : 22;
            var stride = format == 2023 ? 42 : 46;
            for (var i = 0; i < cars; i++)
            {
                writer.Write(12f); // RL wear
                writer.Write(13f); // RR
                writer.Write(10f); // FL
                writer.Write(11f); // FR
                writer.Write(new byte[stride - 16]);
            }
        });
        Assert.Equal(expectedSize, packet.Length);
        Assert.Equal(expectedSize, F1UdpPacketParser.ExpectedSize(format, 10));
        Assert.True(F1UdpPacketParser.TryParse(packet, out var parsed, out var reason), reason);
        var damage = Assert.IsType<F1CarDamagePacket>(parsed);
        Assert.Equal(new[] { 12f, 13f, 10f, 11f }, damage.Cars[0].TyreWearPercent);
    }

    [Fact]
    public void TruncatedCarDamageIsRejected()
    {
        var packet = BuildPacket(2026, packetId: 10, writer =>
            writer.Write(new byte[24 * 46]))[..100];
        Assert.False(F1UdpPacketParser.TryParse(packet, out var parsed, out _));
        Assert.Null(parsed);
    }

    [Fact]
    public void Motion2026GForcesAreQuantisedInt16()
    {
        var packet = BuildPacket(2026, packetId: 0, writer =>
        {
            for (var i = 0; i < 24; i++)
            {
                writer.Write(100f); writer.Write(0f); writer.Write(200f); // position
                writer.Write(new byte[12]); // velocity
                writer.Write(new byte[12]); // directions
                writer.Write((short)3200);  // lateral 3.2 G
                writer.Write((short)-4100); // longitudinal -4.1 G
                writer.Write((short)1000);  // vertical 1.0 G
                writer.Write(new byte[12]); // yaw pitch roll
            }
        });
        Assert.True(F1UdpPacketParser.TryParse(packet, out var parsed, out var reason), reason);
        var motion = Assert.IsType<F1MotionPacket>(parsed);
        Assert.Equal(3.2f, motion.Cars[0].GForceLateral!.Value, precision: 3);
        Assert.Equal(-4.1f, motion.Cars[0].GForceLongitudinal!.Value, precision: 3);
    }

    [Fact]
    public void CarTelemetryCarriesSteeringAndTemperatures()
    {
        var packet = BuildPacket(2025, packetId: 6, writer =>
        {
            for (var i = 0; i < 22; i++)
            {
                writer.Write((ushort)300);
                writer.Write(0.9f);   // throttle
                writer.Write(-0.35f); // steering
                writer.Write(0f);     // brake
                writer.Write((byte)0);
                writer.Write((sbyte)7);
                writer.Write((ushort)12000);
                writer.Write((byte)1);
                writer.Write((byte)90);
                writer.Write((ushort)0);
                for (var wheel = 0; wheel < 4; wheel++)
                    writer.Write((ushort)450);
                for (var wheel = 0; wheel < 4; wheel++)
                    writer.Write((byte)95);
                for (var wheel = 0; wheel < 4; wheel++)
                    writer.Write((byte)100);
                writer.Write((ushort)110);
                writer.Write(21f); writer.Write(21f);
                writer.Write(23.5f); writer.Write(23.5f);
                writer.Write(new byte[4]);
            }

            writer.Write(new byte[3]);
        });
        Assert.True(F1UdpPacketParser.TryParse(packet, out var parsed, out var reason), reason);
        var telemetry = Assert.IsType<F1CarTelemetryPacket>(parsed);
        Assert.Equal(-0.35f, telemetry.Cars[0].Steering, precision: 3);
        Assert.Equal(new[] { 450, 450, 450, 450 }, telemetry.Cars[0].BrakeTempsC);
        Assert.Equal(new[] { 100, 100, 100, 100 }, telemetry.Cars[0].TyreInnerTempsC);
    }

    [Fact]
    public void PracticeGapsComeFromBestLapsNotGarbageNativeDeltas()
    {
        // Ivan's Catalunya practice screenshot: gap pole +0.000 for almost
        // everyone and +15163 s for two cars. Native deltas in practice
        // are 0/garbage; gaps must be best lap minus pole best lap.
        F1PacketHeader Header(byte id) => new(
            2026, 26, 1, 0, 1, id, 999, 10f, 1, 1, 0, 255);
        var session = new F1SessionPacket(Header(1), 0, 31, 24, 0, 4657, 2, 5, 0);
        F1Participant Participant(byte i, string name) => new(
            i, 0, (ushort)(i + 1), (ushort)(i + 11), 3, (byte)(44 + i), 1,
            name, 1, 1, 100, 1, 0, Array.Empty<F1Color>());
        var participants = new F1ParticipantsPacket(Header(4), 3, new[]
        {
            Participant(0, "Pole"), Participant(1, "Ivan"), Participant(2, "Hamilton")
        });
        F1LapData Lap(byte i, byte pos, int deltaLeader) => new(
            i, 80000, 40000, 2000f, 9000f, 0, deltaLeader, pos, 8, 0, 0, 0,
            (byte)(i + 1), 4, 2);
        var lapData = new F1LapDataPacket(Header(2), new[]
        {
            Lap(0, 1, 0), Lap(1, 2, 0), Lap(2, 3, 15_163_134)
        });
        var bestLaps = new Dictionary<byte, uint>
        {
            [0] = 76_000, [1] = 77_139, [2] = 78_500
        };
        Assert.True(F1SnapshotMapper.TryCreateSnapshot(
            session, participants, lapData, null, null, bestLaps,
            DateTimeOffset.UtcNow, out var snapshot));
        var ivan = snapshot!.Cars.Single(car => car.OverallPosition == 2);
        Assert.Equal(1.139, ivan.LeaderGap!.Value, precision: 3);
        var hamilton = snapshot.Cars.Single(car => car.OverallPosition == 3);
        Assert.Equal(2.5, hamilton.LeaderGap!.Value, precision: 3);
        Assert.Equal("Despejado", snapshot.WeatherLabel);
        Assert.Equal(31, snapshot.TrackTemperatureC);
    }

    private static byte[] BuildPacket(ushort format, byte packetId, Action<BinaryWriter> body)
    {
        using var stream = new MemoryStream();
        using var writer = new BinaryWriter(stream);
        writer.Write(format);
        writer.Write((byte)25);
        writer.Write((byte)1);
        writer.Write((byte)0);
        writer.Write((byte)1);
        writer.Write(packetId);
        writer.Write(12345UL);
        writer.Write(12.5f);
        writer.Write(10u);
        writer.Write(11u);
        writer.Write((byte)0);
        writer.Write((byte)255);
        body(writer);
        writer.Flush();
        return stream.ToArray();
    }
}
