using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using TReS.Adapters.F1;
using TReS.Domain;
using Xunit;

namespace TReS.Domain.Tests;

/// <summary>
/// Regression tests for the real-session failure where classification and lap
/// progress arrived but the map stayed a straight band and every gap was an
/// em dash. F1 25 can emit four UDP formats (2023/2024 legacy, 2025 native,
/// 2026 Season Pack) whose packet sizes and strides differ; the feeder now
/// speaks each layout exactly as the official EA specification defines it.
/// </summary>
[Collection("SyntheticTelemetry")]
public sealed class F1FormatCompatibilityTests
{
    [Theory]
    [InlineData((ushort)2023)]
    [InlineData((ushort)2024)]
    [InlineData((ushort)2025)]
    [InlineData((ushort)2026)]
    public async Task Every_udp_format_the_game_can_emit_delivers_motion_xy_and_both_deltas(ushort format)
    {
        var snapshot = await RunFeederAsync(format, feeder => { });

        Assert.Equal(4, snapshot.Cars.Count);
        Assert.All(snapshot.Cars, car => Assert.NotNull(car.WorldPosition));
        var leader = snapshot.Cars.Single(car => car.OverallPosition == 1);
        Assert.Null(leader.IntervalGap);
        Assert.All(snapshot.Cars.Where(car => car.OverallPosition > 1), car =>
        {
            Assert.NotNull(car.LeaderGap);
            Assert.NotNull(car.IntervalGap);
            Assert.Equal(1.0, car.IntervalGap!.Value);
        });
        Assert.Equal(SessionPhase.Race, snapshot.Phase);
    }

    [Fact]
    public async Task Qualifying_sentinel_deltas_are_replaced_by_best_lap_gaps()
    {
        // In practice/qualifying LapData deltas arrive as the 65535/255
        // sentinel; the gaps must then come from Session History best laps
        // (feeder: car i best = 90 s + i s) instead of staying empty.
        var snapshot = await RunFeederAsync(2026, feeder =>
        {
            feeder.SessionType = 5; // Qualifying
            feeder.DeltaSentinel = true;
        });

        Assert.Equal(SessionPhase.Qualifying, snapshot.Phase);
        Assert.All(snapshot.Cars, car => Assert.NotNull(car.BestLap));
        var fourth = snapshot.Cars.Single(car => car.OverallPosition == 4);
        Assert.Equal(3.0, fourth.LeaderGap!.Value);
        Assert.Equal(1.0, fourth.IntervalGap!.Value);
    }

    [Fact]
    public void Expected_sizes_match_the_official_specification()
    {
        Assert.Equal(1349, F1UdpPacketParser.ExpectedSize(2025, 0));
        Assert.Equal(1325, F1UdpPacketParser.ExpectedSize(2026, 0));
        Assert.Equal(1285, F1UdpPacketParser.ExpectedSize(2024, 2));
        Assert.Equal(1131, F1UdpPacketParser.ExpectedSize(2023, 2));
        Assert.Equal(1399, F1UdpPacketParser.ExpectedSize(2026, 2));
        Assert.Equal(1306, F1UdpPacketParser.ExpectedSize(2023, 4));
        Assert.Equal(1350, F1UdpPacketParser.ExpectedSize(2024, 4));
        Assert.Equal(1284, F1UdpPacketParser.ExpectedSize(2025, 4));
        Assert.Equal(1470, F1UdpPacketParser.ExpectedSize(2026, 4));
    }

    private static async Task<SessionSnapshot> RunFeederAsync(ushort format, Action<F1Feeder> configure)
    {
        var port = SyntheticFeeder.FreeUdpPort();
        await using var adapter = new F1UdpTelemetryAdapter(port);
        using var feeder = new F1Feeder(port, format);
        configure(feeder);
        using var lifetime = new CancellationTokenSource();
        var feederTask = feeder.RunAsync(lifetime.Token);
        await adapter.StartAsync(CancellationToken.None);
        try
        {
            var deadline = DateTimeOffset.UtcNow + TimeSpan.FromSeconds(10);
            SessionSnapshot? snapshot = null;
            while (DateTimeOffset.UtcNow < deadline)
            {
                snapshot = await adapter.ReadLatestAsync(CancellationToken.None);
                if (snapshot is { Cars.Count: 4 } &&
                    snapshot.Cars.All(car => car.WorldPosition is not null && car.BestLap is not null))
                    break;
                await Task.Delay(50);
            }

            Assert.NotNull(snapshot);
            Assert.Contains($"formato {format}", adapter.DetailDiagnostics);
            Assert.Contains("Motion", adapter.DetailDiagnostics);
            Assert.Equal(0, adapter.PacketsRejected);
            return snapshot!;
        }
        finally
        {
            lifetime.Cancel();
            await adapter.StopAsync(CancellationToken.None);
            try
            {
                await feederTask;
            }
            catch (OperationCanceledException)
            {
            }
        }
    }
}
