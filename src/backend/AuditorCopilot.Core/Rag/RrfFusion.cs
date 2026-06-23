namespace AuditorCopilot.Core.Rag;

/// <summary>One fused candidate: its RRF score and the 1-based ranks it held in each leg (null = absent).</summary>
public sealed record FusedHit(string ChunkId, double RrfScore, int? VecRank, int? FtsRank);

/// <summary>
/// Reciprocal-rank fusion of the vector and FTS5 result lists (D5A):
/// <c>score(c) = Σ_i 1/(k + rank_i(c))</c> over the legs that contain <c>c</c>, with 1-based ranks.
/// Deterministic for fixed inputs (D5C); ties broken by chunk_id ordinal so the order is stable.
/// </summary>
public static class RrfFusion
{
    public static IReadOnlyList<FusedHit> Merge(
        IReadOnlyList<RawHit> vecHits,
        IReadOnlyList<RawHit> ftsHits,
        int k)
    {
        if (k <= 0) throw new ArgumentOutOfRangeException(nameof(k), "RRF k must be > 0");

        var vecRank = FirstRanks(vecHits);
        var ftsRank = FirstRanks(ftsHits);

        var ids = new HashSet<string>(StringComparer.Ordinal);
        ids.UnionWith(vecRank.Keys);
        ids.UnionWith(ftsRank.Keys);

        var fused = new List<FusedHit>(ids.Count);
        foreach (var id in ids)
        {
            double score = 0;
            int? vr = vecRank.TryGetValue(id, out var v) ? v : null;
            int? fr = ftsRank.TryGetValue(id, out var f) ? f : null;
            if (vr is not null) score += 1.0 / (k + vr.Value);
            if (fr is not null) score += 1.0 / (k + fr.Value);
            fused.Add(new FusedHit(id, score, vr, fr));
        }

        // Highest RRF first; deterministic tie-break by chunk_id ordinal (D5A).
        return fused
            .OrderByDescending(h => h.RrfScore)
            .ThenBy(h => h.ChunkId, StringComparer.Ordinal)
            .ToList();
    }

    /// <summary>1-based rank of the FIRST occurrence of each chunk id (defends against dup ids in a leg).</summary>
    static Dictionary<string, int> FirstRanks(IReadOnlyList<RawHit> hits)
    {
        var ranks = new Dictionary<string, int>(StringComparer.Ordinal);
        for (var i = 0; i < hits.Count; i++)
            ranks.TryAdd(hits[i].ChunkId, i + 1);
        return ranks;
    }
}
