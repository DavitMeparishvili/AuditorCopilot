using AuditorCopilot.Core.Rag;

namespace AuditorCopilot.Core.Tests.Rag;

public sealed class RrfFusionTests
{
    [Fact]
    public void ItemInBothLegs_OutranksItemInOneLeg()
    {
        var vec = new[] { new RawHit("a", 0.9), new RawHit("b", 0.8) };
        var fts = new[] { new RawHit("a", 1.0), new RawHit("c", 0.5) };

        var fused = RrfFusion.Merge(vec, fts, 60);

        Assert.Equal("a", fused[0].ChunkId);             // present in both legs → highest
        Assert.NotNull(fused[0].VecRank);
        Assert.NotNull(fused[0].FtsRank);
    }

    [Fact]
    public void KnownRanks_ProduceExpectedScore()
    {
        // a is rank 1 in both legs: 1/(60+1) + 1/(60+1)
        var fused = RrfFusion.Merge([new RawHit("a", 0)], [new RawHit("a", 0)], 60);
        Assert.Single(fused);
        Assert.Equal(2.0 / 61.0, fused[0].RrfScore, 9);
    }

    [Fact]
    public void Deterministic_TieBrokenByChunkIdOrdinal()
    {
        // Both only in the vec leg at rank 1 is impossible; give each rank 1 in one leg → equal scores.
        var vec = new[] { new RawHit("z", 0) };
        var fts = new[] { new RawHit("a", 0) };
        var fused = RrfFusion.Merge(vec, fts, 60);
        Assert.Equal(2, fused.Count);
        Assert.Equal("a", fused[0].ChunkId);   // equal score → ordinal tie-break
        Assert.Equal("z", fused[1].ChunkId);
    }

    [Fact]
    public void LargerK_FlattensScores()
    {
        var smallK = RrfFusion.Merge([new RawHit("a", 0)], [], 1)[0].RrfScore;
        var largeK = RrfFusion.Merge([new RawHit("a", 0)], [], 1000)[0].RrfScore;
        Assert.True(largeK < smallK);
    }

    [Fact]
    public void InvalidK_Throws() =>
        Assert.Throws<ArgumentOutOfRangeException>(() => RrfFusion.Merge([], [], 0));
}
