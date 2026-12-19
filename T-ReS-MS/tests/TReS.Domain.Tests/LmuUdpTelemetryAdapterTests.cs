using System.Net;
using System.Net.Sockets;
using System.Text;
using TReS.Adapters.LMU;
using Xunit;

namespace TReS.Domain.Tests;

public sealed class LmuUdpTelemetryAdapterTests
{
    [Fact]
    public async Task Receives_and_publishes_a_complete_scoring_grid_over_loopback_udp()
    {
        using var portProbe = new UdpClient(0);
        var port = ((IPEndPoint)portProbe.Client.LocalEndPoint!).Port;
        portProbe.Close();

        await using var adapter = new LmuUdpTelemetryAdapter(port, IPAddress.Loopback);
        await adapter.StartAsync(CancellationToken.None);

        using var sender = new UdpClient();
        var session = """
        {"Type":"ScoringInfoV01","mTrackName":"Spa","mNumVehicles":1,"mLapDist":7000,
         "mCurrentET":100.0,"mEndET":3600.0,"mSession":10,"mGamePhase":5}
        """;
        var scoring = """
        {"Type":"ScoringVehicles","mScoringSeq":4,"mChunk":0,"mVehicles":[
          {"mID":1,"mDriverName":"Driver One","mVehicleName":"Porsche 963","mVehicleClass":"Hypercar",
           "mPlace":1,"mTotalLaps":2,"mBestLapTime":120.5,"mLastLapTime":121.0,
           "mTimeBehindLeader":0.0,"mLapsBehindLeader":0,"mLapDist":3500.0,
           "mPos":{"x":1.0,"y":2.0,"z":3.0}}
        ]}
        """;

        await sender.SendAsync(Encoding.UTF8.GetBytes(session), new IPEndPoint(IPAddress.Loopback, port));
        await sender.SendAsync(Encoding.UTF8.GetBytes(scoring), new IPEndPoint(IPAddress.Loopback, port));

        TReS.Domain.SessionSnapshot? snapshot = null;
        for (var attempt = 0; attempt < 50 && snapshot is null; attempt++)
        {
            await Task.Delay(20);
            snapshot = await adapter.ReadLatestAsync(CancellationToken.None);
        }

        Assert.NotNull(snapshot);
        var car = Assert.Single(snapshot!.Cars);
        Assert.Equal("Driver One", car.Driver.DisplayName);
        Assert.Equal("Porsche 963", car.Driver.CarModel);
        Assert.Equal("Hypercar", car.Driver.VehicleClass);
        Assert.Equal(0.0, car.Gap!.Value);
    }

    [Fact]
    public async Task Stop_releases_udp_listener_and_updates_state()
    {
        using var portProbe = new UdpClient(0);
        var port = ((IPEndPoint)portProbe.Client.LocalEndPoint!).Port;
        portProbe.Close();

        var adapter = new LmuUdpTelemetryAdapter(port, IPAddress.Loopback);
        await adapter.StartAsync(CancellationToken.None);
        Assert.Equal(TReS.Domain.AdapterConnectionState.Connected, adapter.State);

        await adapter.StopAsync(CancellationToken.None);

        Assert.Equal(TReS.Domain.AdapterConnectionState.Disconnected, adapter.State);
        await adapter.DisposeAsync();
    }

    [Fact]
    public void Rejects_invalid_port()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new LmuUdpTelemetryAdapter(0));
    }
}
