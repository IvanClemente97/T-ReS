using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using TReS.Adapters.F1;
using TReS.Domain;
using TReS.Telemetry;
using Xunit;

namespace TReS.Domain.Tests;

public sealed class EngineerModeTests
{
    // ---- Car Setups parser (PacketId 5), every format ----

    [Theory]
    [InlineData((ushort)2023, 1111)]
    [InlineData((ushort)2024, 1133)]
    [InlineData((ushort)2025, 1133)]
    [InlineData((ushort)2026, 1233)]
    public void CarSetupsParsesEveryFormatWithOfficialSize(ushort format, int expectedSize)
    {
        var packet = BuildCarSetupsPacket(format);
        Assert.Equal(expectedSize, packet.Length);
        Assert.Equal(expectedSize, F1UdpPacketParser.ExpectedSize(format, 5));
        Assert.True(F1UdpPacketParser.TryParse(packet, out var parsed, out var reason), reason);
        var setups = Assert.IsType<F1CarSetupsPacket>(parsed);
        Assert.Equal(format == 2026 ? 24 : 22, setups.Cars.Count);
        var player = setups.Cars[0];
        Assert.Equal((byte)32, player.FrontWing);
        Assert.Equal((byte)28, player.RearWing);
        Assert.Equal(-3.40f, player.FrontCamber);
        Assert.Equal((byte)56, player.BrakeBias);
        if (format == 2023)
            Assert.Null(player.EngineBraking);
        else
            Assert.Equal((byte?)70, player.EngineBraking);
        // Wire order RL, RR, FL, FR.
        Assert.Equal(new[] { 21.0f, 21.0f, 23.5f, 23.5f }, player.TyrePressuresPsi);
        Assert.Equal(33f, setups.NextFrontWingValue);
    }

    [Fact]
    public void TruncatedCarSetupsIsRejectedNotHalfApplied()
    {
        var packet = BuildCarSetupsPacket(2026)[..100];
        Assert.False(F1UdpPacketParser.TryParse(packet, out var parsed, out var reason));
        Assert.Null(parsed);
        Assert.NotNull(reason);
    }

    private static byte[] BuildCarSetupsPacket(ushort format)
    {
        using var stream = new MemoryStream();
        using var writer = new BinaryWriter(stream);
        writer.Write(format);
        writer.Write((byte)25);
        writer.Write((byte)1);
        writer.Write((byte)0);
        writer.Write((byte)1);
        writer.Write((byte)5); // PacketId at offset 6
        writer.Write(12345UL);
        writer.Write(12.5f);
        writer.Write(10u);
        writer.Write(11u);
        writer.Write((byte)0); // player index
        writer.Write((byte)255);
        var cars = format == 2026 ? 24 : 22;
        for (var i = 0; i < cars; i++)
        {
            writer.Write((byte)32);
            writer.Write((byte)28);
            writer.Write((byte)55);
            writer.Write((byte)45);
            writer.Write(-3.40f);
            writer.Write(-1.90f);
            writer.Write(0.05f);
            writer.Write(0.15f);
            writer.Write((byte)35);
            writer.Write((byte)12);
            writer.Write((byte)8);
            writer.Write((byte)6);
            writer.Write((byte)22);
            writer.Write((byte)38);
            writer.Write((byte)98);
            writer.Write((byte)56);
            if (format != 2023)
                writer.Write((byte)70);
            writer.Write(21.0f);
            writer.Write(21.0f);
            writer.Write(23.5f);
            writer.Write(23.5f);
            writer.Write((byte)0);
            writer.Write(12.5f);
        }

        writer.Write(33f);
        writer.Flush();
        return stream.ToArray();
    }

    // ---- Layout selection ----

    [Theory]
    [InlineData(SessionPhase.Qualifying, EngineerLayout.Qualifying)]
    [InlineData(SessionPhase.Race, EngineerLayout.Race)]
    [InlineData(SessionPhase.Practice, EngineerLayout.Practice)]
    [InlineData(SessionPhase.TimeAttack, EngineerLayout.Neutral)]
    [InlineData(SessionPhase.Unknown, EngineerLayout.Neutral)]
    [InlineData(SessionPhase.Finished, EngineerLayout.Neutral)]
    public void LayoutFollowsSessionAutomatically(SessionPhase phase, EngineerLayout expected) =>
        Assert.Equal(expected, EngineerLayoutSelector.Select(phase));

    // ---- Sector analysis ----

    [Fact]
    public void SectorAnalysisFindsWeakestTheoreticalAndCut()
    {
        var snapshot = QualifyingSnapshot(cars: 20, detail: "Q2");
        var report = EngineerSectorAnalyzer.Analyze(snapshot);
        Assert.Equal(10, report.EliminationCutPosition);
        Assert.Equal(2, report.WeakestSector!.Sector);
        Assert.NotNull(report.TheoreticalBestLap);
        Assert.True(Math.Abs(report.TheoreticalBestLap!.Value.TotalSeconds - 80.982) < 0.001);
        Assert.True(report.Sectors[1].DeltaToAbsoluteBest!.Value.TotalSeconds > 0.3);
        // Absolute best sector is purple; player's own best is green.
        var leader = snapshot.Cars[0];
        var player = snapshot.Cars.First(car => car.IsPlayer);
        Assert.Equal(SectorColour.Purple, EngineerSectorAnalyzer.ColourFor(leader, 1, report));
        Assert.Equal(SectorColour.Green, EngineerSectorAnalyzer.ColourFor(player, 1, report));
    }

    [Fact]
    public void PurpleSectorNeverTurnsGreenAndSlowerSectorIsYellow()
    {
        var snapshot = QualifyingSnapshot(20, "Q2");
        var report = EngineerSectorAnalyzer.Analyze(snapshot);
        var leader = snapshot.Cars[0];
        var player = snapshot.Cars.First(car => car.IsPlayer);
        // Session-best value on screen: purple, even for the player
        // (personal best that is also absolute best stays purple).
        Assert.Equal(SectorColour.Purple, EngineerSectorAnalyzer.ColourForValue(
            player, 1, report.Sectors[0].AbsoluteBest, report));
        Assert.Equal(SectorColour.Purple, EngineerSectorAnalyzer.ColourForValue(
            leader, 1, leader.BestSector1Time, report));
        // Personal best but not session best: green.
        Assert.Equal(SectorColour.Green, EngineerSectorAnalyzer.ColourForValue(
            player, 1, player.BestSector1Time, report));
        // Slower than personal best: yellow, not green.
        Assert.Equal(SectorColour.Yellow, EngineerSectorAnalyzer.ColourForValue(
            player, 1, player.BestSector1Time!.Value + TimeSpan.FromSeconds(0.4), report));
        Assert.Equal(SectorColour.Unknown, EngineerSectorAnalyzer.ColourForValue(
            player, 1, null, report));
    }

    [Fact]
    public void AdvisorNeverRecommendsSetupChangesInRace()
    {
        // Same weak-sector data that yields setup advice in qualifying.
        var qualifying = QualifyingSnapshot(20, "Q2");
        var race = qualifying with
        {
            Phase = SessionPhase.Race,
            SessionDetail = "Carrera",
            TotalLaps = 57
        };
        var recommendations = EngineerAdvisor.Advise(
            race, EngineerSectorAnalyzer.Analyze(race));
        Assert.DoesNotContain(recommendations, r => r.IsSetupChange);
        var qualifyingRecommendations = EngineerAdvisor.Advise(
            qualifying, EngineerSectorAnalyzer.Analyze(qualifying));
        Assert.Contains(qualifyingRecommendations, r => r.IsSetupChange);
    }

    [Fact]
    public void NoCutInventedForUnknownFieldOrSession()
    {
        Assert.Null(EngineerSectorAnalyzer.Analyze(QualifyingSnapshot(24, "Q1")).EliminationCutPosition);
        Assert.Null(EngineerSectorAnalyzer.Analyze(QualifyingSnapshot(20, "Clasificación corta")).EliminationCutPosition);
        Assert.Equal(15, EngineerSectorAnalyzer.Analyze(QualifyingSnapshot(20, "Q1")).EliminationCutPosition);
    }

    private static SessionSnapshot QualifyingSnapshot(int cars, string detail)
    {
        var list = new List<CarTelemetry>();
        for (var i = 0; i < cars; i++)
        {
            var isPlayer = i == 11;
            list.Add(new CarTelemetry(
                new DriverIdentity($"d{i}", isPlayer ? "Ivan" : $"Piloto {i}", null, null, "Equipo", "F1"),
                i + 1, null, 7,
                TimeSpan.FromSeconds(81), TimeSpan.FromSeconds(80.389 + i * 0.1),
                null, null, null, null, "#FFFFFF")
            {
                ParticipantId = $"car{i}",
                RaceNumber = i + 1,
                IsPlayer = isPlayer,
                BestSector1Time = TimeSpan.FromSeconds(isPlayer ? 27.214 : 27.102 + i * 0.02),
                BestSector2Time = TimeSpan.FromSeconds(isPlayer ? 25.891 : 25.579 + i * 0.02),
                BestSector3Time = TimeSpan.FromSeconds(isPlayer ? 27.877 : 27.616 + i * 0.02)
            });
        }

        return new SessionSnapshot("f1", "Melbourne", null, DateTimeOffset.UtcNow, list)
        {
            SessionId = "test",
            Phase = SessionPhase.Qualifying,
            SessionDetail = detail,
            PlayerSetup = DemoSetup()
        };
    }

    private static CarSetup DemoSetup(int frontWing = 32, double frontPressure = 23.5) => new(
        frontWing, 28, 55, 45, -3.40, -1.90, 0.05, 0.15,
        35, 12, 8, 6, 22, 38, 98, 56, 70,
        new[] { frontPressure, frontPressure, 21.0, 21.0 }, 0, 12.5);

    // ---- Advisor rules ----

    [Fact]
    public void AdvisorRecommendsConditionalWingTestForWeakSector()
    {
        var snapshot = QualifyingSnapshot(20, "Q2");
        var report = EngineerSectorAnalyzer.Analyze(snapshot);
        var recommendations = EngineerAdvisor.Advise(snapshot, report);
        var weak = recommendations.First(r => r.Key == "sector-debil-2");
        Assert.Contains("+1 de alerón delantero", weak.Detail);
        Assert.Contains("Tú aplicas el ajuste", weak.Detail);
        // Player P12 in Q2 is outside the P10 cut.
        Assert.Contains(recommendations, r => r.Key == "corte-fuera");
    }

    [Fact]
    public void AdvisorSaysNoDataInsteadOfGenericAdvice()
    {
        var car = new CarTelemetry(
            new DriverIdentity("d0", "Ivan", null, null, null, null),
            1, null, 0, null, null, null, null, null, null, null)
        {
            IsPlayer = true,
            ParticipantId = "car0"
        };
        var snapshot = new SessionSnapshot("f1", "X", null, DateTimeOffset.UtcNow, new[] { car })
        {
            Phase = SessionPhase.Qualifying,
            SessionDetail = "Q1"
        };
        var recommendations = EngineerAdvisor.Advise(
            snapshot, EngineerSectorAnalyzer.Analyze(snapshot));
        Assert.Single(recommendations);
        Assert.Equal("sin-datos", recommendations[0].Key);
    }

    [Fact]
    public void AdvisorRaceGapAndFuelRules()
    {
        var player = RaceCar(5, isPlayer: true, interval: 0.6, tyreAge: 26, fuelLaps: 9.0);
        var behind = RaceCar(6, isPlayer: false, interval: 0.5, tyreAge: 8, fuelLaps: null);
        var ahead = RaceCar(4, isPlayer: false, interval: 2.0, tyreAge: 20, fuelLaps: null);
        var snapshot = new SessionSnapshot(
            "f1", "Melbourne", null, DateTimeOffset.UtcNow, new[] { ahead, player, behind })
        {
            Phase = SessionPhase.Race,
            SessionDetail = "Carrera",
            TotalLaps = 57,
            PlayerSetup = DemoSetup()
        };
        var recommendations = EngineerAdvisor.Advise(
            snapshot, EngineerSectorAnalyzer.Analyze(snapshot));
        Assert.Contains(recommendations, r => r.Key == "ataque-drs");
        Assert.Contains(recommendations, r => r.Key == "defensa");
        Assert.Contains(recommendations, r => r.Key == "combustible");
    }

    private static CarTelemetry RaceCar(
        int position, bool isPlayer, double interval, int tyreAge, double? fuelLaps) =>
        new(new DriverIdentity($"d{position}", $"Piloto {position}", null, null, "Equipo", "F1"),
            position, null, 47,
            TimeSpan.FromSeconds(82), TimeSpan.FromSeconds(81),
            null, null, null, null, "#FFFFFF")
        {
            ParticipantId = $"car{position}",
            IsPlayer = isPlayer,
            IntervalGap = new GapMeasurement(interval, GapKind.TimeToCarAhead, GapUnit.Seconds),
            TyreCompound = "Medio",
            TyreAgeLaps = tyreAge,
            FuelRemainingLaps = fuelLaps,
            FuelInTankKg = fuelLaps is null ? null : 20
        };

    [Fact]
    public void SetupChangeTrackerDetectsChangeAndEffect()
    {
        var tracker = new SetupChangeTracker();
        var before = QualifyingSnapshot(20, "Q2");
        tracker.Observe(before, DateTimeOffset.UtcNow);
        Assert.Empty(tracker.LastChanges);

        var after = before with { PlayerSetup = DemoSetup(frontWing: 33) };
        tracker.Observe(after, DateTimeOffset.UtcNow);
        Assert.Single(tracker.LastChanges);
        Assert.Equal("Alerón delantero", tracker.LastChanges[0].Field);

        // Player improves S2 after the change: advisor reports it.
        var improvedCars = after.Cars.Select(car => car.IsPlayer
            ? car with { BestSector2Time = TimeSpan.FromSeconds(25.800) }
            : car).ToArray();
        var improved = after with { Cars = improvedCars };
        var recommendations = EngineerAdvisor.Advise(
            improved, EngineerSectorAnalyzer.Analyze(improved), tracker);
        Assert.Contains(recommendations, r => r.Key.StartsWith("cambio-mejora", StringComparison.Ordinal));
    }

    // ---- Voice events ----

    private static EngineerVoiceInput VoiceInput(
        EngineerLayout layout = EngineerLayout.Qualifying,
        string? detail = "Q2",
        bool retained = false,
        string? recommendationKey = null,
        int? completedLaps = 7,
        TimeSpan? bestLap = null,
        double? gapBehind = null) => new(
        EngineerEnabled: true,
        VoiceEnabled: true,
        Retained: retained,
        Layout: layout,
        SessionDetail: detail,
        PlayerPosition: 12,
        CompletedLaps: completedLaps,
        PlayerBestLap: bestLap ?? TimeSpan.FromSeconds(80.982),
        RecommendationKey: recommendationKey,
        RecommendationVoiceText: recommendationKey is null ? null : "Prueba un punto más de alerón.",
        GapAheadSeconds: null,
        GapBehindSeconds: gapBehind);

    [Fact]
    public void VoiceAnnouncesLayoutChangeOnceAndStaysQuietOnRetained()
    {
        var events = new EngineerVoiceEvents();
        var now = DateTimeOffset.UtcNow;
        Assert.Null(events.Observe(VoiceInput(), now)); // activation syncs silently
        Assert.Null(events.Observe(VoiceInput(), now.AddSeconds(1)));
        var phrase = events.Observe(
            VoiceInput(EngineerLayout.Race, "Carrera"), now.AddSeconds(20));
        Assert.Contains("carrera", phrase);
        Assert.Null(events.Observe(
            VoiceInput(EngineerLayout.Race, "Carrera", retained: true), now.AddSeconds(30)));
        Assert.Null(events.Observe(
            VoiceInput(EngineerLayout.Race, "Carrera"), now.AddSeconds(31)));
    }

    [Fact]
    public void VoiceRecommendationCooldownPreventsSpam()
    {
        var events = new EngineerVoiceEvents();
        var now = DateTimeOffset.UtcNow;
        Assert.Null(events.Observe(VoiceInput(), now));
        var first = events.Observe(VoiceInput(recommendationKey: "sector-debil-2"), now.AddSeconds(5));
        Assert.NotNull(first);
        // Same key again: silent. New key inside cooldown: silent, but not
        // swallowed — it speaks once cooldown expires.
        Assert.Null(events.Observe(VoiceInput(recommendationKey: "sector-debil-2"), now.AddSeconds(10)));
        Assert.Null(events.Observe(VoiceInput(recommendationKey: "corte-fuera"), now.AddSeconds(20)));
        var later = events.Observe(VoiceInput(recommendationKey: "corte-fuera"), now.AddSeconds(70));
        Assert.NotNull(later);
    }

    [Fact]
    public void VoiceDisabledNeverSpeaks()
    {
        var events = new EngineerVoiceEvents();
        var input = VoiceInput() with { VoiceEnabled = false };
        Assert.Null(events.Observe(input, DateTimeOffset.UtcNow));
        Assert.Null(events.Observe(
            input with { Layout = EngineerLayout.Race }, DateTimeOffset.UtcNow.AddMinutes(1)));
    }
}
