using System;
using System.Text;
using TReS.Adapters.LMU;
using TReS.Domain;
using Xunit;

namespace TReS.Domain.Tests;

/// <summary>Synthetic LMU-Socket variants derived from the documented
/// 0.2.2 protocol (scoring chunks, mIsPlayer, mTimeBehindNext). Not a
/// real LMU session: that validation is Ivan's.</summary>
public sealed class LmuTolerantParserTests
{
    private static byte[] Json(string text) => Encoding.UTF8.GetBytes(text);

    [Fact]
    public void VariantTypesAndMissingOptionalFieldsStillParse()
    {
        Assert.True(LmuJsonPacketParser.TryParseSessionInfo(Json(
            "{\"type\":\"scoringinfov01\",\"mTrackName\":\"Spa\",\"mNumVehicles\":\"2\"," +
            "\"mLapDist\":7004,\"mCurrentET\":100,\"mEndET\":3700,\"mSession\":10,\"mGamePhase\":5}"),
            out var session));
        Assert.True(LmuJsonPacketParser.TryParseScoringChunk(Json(
            "{\"Type\":\"ScoringVehicles\",\"mScoringSeq\":7,\"mChunk\":0,\"mVehicles\":[" +
            "{\"mID\":1,\"mDriverName\":\"IVAN\",\"mPlace\":2,\"mTotalLaps\":3,\"mIsPlayer\":1," +
            "\"mTimeBehindLeader\":1.5,\"mTimeBehindNext\":1.5,\"mNumPitstops\":1,\"mSector\":1," +
            "\"mPos\":[10,2,30],\"mLapDist\":3502}," +
            "{\"mID\":2,\"mPlace\":1}," +
            "{\"sinId\":true}]}"), out var chunk));
        Assert.Equal(2, chunk!.Vehicles.Count); // bad vehicle skipped, chunk kept
        var assembler = new LmuScoringChunkAssembler();
        assembler.SetExpectedVehicleCount(session!.VehicleCount);
        var assembly = assembler.Accept(chunk);
        Assert.True(LmuSnapshotMapper.TryCreateSnapshot(session, assembly,
            DateTimeOffset.UtcNow, out var snapshot));
        Assert.Equal(SessionPhase.Race, snapshot!.Phase);
        Assert.Equal(TimeSpan.FromSeconds(3600), snapshot.SessionTimeRemaining);
        var player = Assert.Single(snapshot.Cars, c => c.IsPlayer);
        Assert.Equal(1, player.CurrentSector); // ISI mSector 1 = sector 1
        Assert.Equal(1, player.PitStops);
        Assert.Equal(1.5, player.IntervalGap!.Value);
        Assert.Equal(0.5, player.LapProgress!.Value, 3);
    }

    [Fact]
    public void UnknownSessionValueStaysUnknown()
    {
        Assert.True(LmuJsonPacketParser.TryParseSessionInfo(Json(
            "{\"Type\":\"ScoringInfoV01\",\"mNumVehicles\":1,\"mSession\":99}"), out var session));
        Assert.True(LmuJsonPacketParser.TryParseScoringChunk(Json(
            "{\"Type\":\"ScoringVehicles\",\"mVehicles\":[{\"mID\":1}]}"), out var chunk));
        var assembler = new LmuScoringChunkAssembler();
        assembler.SetExpectedVehicleCount(1);
        Assert.True(LmuSnapshotMapper.TryCreateSnapshot(session!, assembler.Accept(chunk!),
            DateTimeOffset.UtcNow, out var snapshot));
        Assert.Equal(SessionPhase.Unknown, snapshot!.Phase);
    }
}
