using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;
using System.Threading;
using TReS.Adapters.AC1;
using TReS.Domain;
using Xunit;

namespace TReS.Domain.Tests;

public sealed class Ac1JsonTelemetryAdapterTests
{
    [Fact]
    public async Task Reads_bridge_snapshot_and_maps_all_cars_and_metadata()
    {
        var path = Path.GetTempFileName();
        try
        {
            var now = DateTimeOffset.UtcNow;
            await File.WriteAllTextAsync(path, JsonSerializer.Serialize(Snapshot(now, new[]
            {
                Car(0, true, "Player One", 1, 1, 3500, 0.5, 120000),
                Car(1, false, "Driver Two", 2, 2, 2000, 0.28, 121000)
            })));

            var adapter = new Ac1JsonTelemetryAdapter(path);
            await adapter.StartAsync(CancellationToken.None);
            var snapshot = await adapter.ReadLatestAsync(CancellationToken.None);

            Assert.NotNull(snapshot);
            Assert.Equal("ks_silverstone", snapshot!.TrackName);
            Assert.Equal("ks_silverstone:gp", snapshot.TrackId);
            Assert.Equal(2, snapshot.Cars.Count);
            var player = snapshot.Cars[0];
            Assert.True(player.IsPlayer);
            Assert.Equal("Porsche 911 GT3 R", player.Driver.CarModel);
            Assert.Equal("Porsche", player.Driver.Manufacturer);
            Assert.Equal("Team Red", player.Driver.TeamName);
            Assert.Equal("GT3", player.Driver.VehicleClass);
            Assert.Equal("#FF3300", player.TeamColor);
            Assert.Equal(1, player.OverallPosition);
            Assert.Equal(TimeSpan.FromMilliseconds(120000), player.BestLap);
            Assert.Equal(PositionKind.TrackLocal2D, player.Position!.Kind);
            await adapter.DisposeAsync();
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public async Task Uses_track_progress_when_world_coordinates_are_missing()
    {
        var path = Path.GetTempFileName();
        try
        {
            await File.WriteAllTextAsync(path, JsonSerializer.Serialize(Snapshot(DateTimeOffset.UtcNow,
                new[] { Car(0, true, "Player", 1, 1, null, 0.75, null) })));
            var adapter = new Ac1JsonTelemetryAdapter(path);

            var snapshot = await adapter.ReadLatestAsync(CancellationToken.None);

            Assert.Equal(PositionKind.TrackProgress, Assert.Single(snapshot!.Cars).Position!.Kind);
            Assert.Equal(0.75, snapshot.Cars[0].Position!.Progress);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public async Task Rejects_stale_bridge_snapshot()
    {
        var path = Path.GetTempFileName();
        try
        {
            await File.WriteAllTextAsync(path, JsonSerializer.Serialize(Snapshot(DateTimeOffset.UtcNow.AddSeconds(-5),
                new[] { Car(0, true, "Player", 1, 1, 1000, 0.2, null) })));
            var adapter = new Ac1JsonTelemetryAdapter(path, TimeSpan.FromSeconds(1));

            Assert.Null(await adapter.ReadLatestAsync(CancellationToken.None));
            Assert.Contains("stale", adapter.LastError, StringComparison.OrdinalIgnoreCase);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public async Task Rejects_wrong_protocol_or_duplicate_car_ids()
    {
        var path = Path.GetTempFileName();
        try
        {
            var dto = Snapshot(DateTimeOffset.UtcNow, new[]
            {
                Car(0, true, "Player", 1, 1, 1000, 0.2, null),
                Car(0, false, "Duplicate", 2, 2, 2000, 0.4, null)
            });
            await File.WriteAllTextAsync(path, JsonSerializer.Serialize(dto));
            var adapter = new Ac1JsonTelemetryAdapter(path);

            Assert.Null(await adapter.ReadLatestAsync(CancellationToken.None));
            Assert.Equal(AdapterConnectionState.Faulted, adapter.State);
        }
        finally
        {
            File.Delete(path);
        }
    }

    private static object Snapshot(DateTimeOffset timestamp, object[] cars) => new
    {
        protocol_version = 1,
        simulator = "assetto_corsa_2014",
        published_at_unix_s = timestamp.ToUnixTimeMilliseconds() / 1000.0,
        track = "ks_silverstone",
        layout = "gp",
        session_type = (string?)null,
        lap_times_complete = true,
        player = new { },
        cars
    };

    private static object Car(int id, bool isPlayer, string driver, int position, int laps,
        double? worldX, double? progress, int? bestLap) => new
    {
        car_id = id,
        source = "assetto_corsa_python_api",
        is_player = isPlayer,
        driver_name = driver,
        car_name = "ks_porsche_911_gt3_r",
        display_name = "Porsche 911 GT3 R",
        lap_count = laps,
        official_position = position,
        realtime_position = position,
        best_lap_time_ms = bestLap,
        finished = false,
        world_x = worldX,
        world_z = worldX.HasValue ? 100.0 : (double?)null,
        track_position = progress,
        speed_kmh = 220.0,
        brand = "Porsche",
        vehicle_class = "GT3",
        team_name = "Team Red",
        team_color = "#FF3300"
    };
}
