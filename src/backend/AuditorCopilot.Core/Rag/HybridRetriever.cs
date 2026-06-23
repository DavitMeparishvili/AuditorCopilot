using AuditorCopilot.Core.Embeddings;
using Microsoft.Extensions.Options;

namespace AuditorCopilot.Core.Rag;

/// <summary>
/// §4.4 hybrid retrieval: embed the question locally → per-tier vec + FTS5 candidate lists → RRF
/// merge (D5A) → child→parent rollup (small-to-big, D53) → two-tier merge with tier tags. Both tiers
/// are always searched when a global library is configured (§6.13); results are tier-tagged so the
/// agent can surface client-vs-firm conflicts rather than silently resolve them.
/// </summary>
public sealed class HybridRetriever(
    IEmbedder embedder,
    IEnumerable<IDocumentIndex> indexes,
    IOptions<RagOptions> options)
{
    readonly IReadOnlyList<IDocumentIndex> _indexes = indexes.ToList();
    readonly RagOptions _opt = options.Value;

    /// <param name="tier">"engagement" | "global" | "any".</param>
    public async Task<IReadOnlyList<RetrievedChunk>> SearchAsync(
        string question, int? topN, string tier, CancellationToken ct)
    {
        var finalTopN = Math.Clamp(topN ?? _opt.FinalTopN, 1, _opt.FinalTopNMax);
        var qv = embedder.Embed(question).Vector;

        var rolled = new List<RetrievedChunk>();
        foreach (var index in _indexes)
        {
            if (!string.Equals(tier, "any", StringComparison.OrdinalIgnoreCase) &&
                !string.Equals(tier, index.Tier, StringComparison.OrdinalIgnoreCase))
                continue;

            var vecHits = await index.VecSearchAsync(qv, _opt.VecTopK, ct);
            var ftsHits = await index.FtsSearchAsync(question, _opt.FtsTopK, ct);
            var fused = RrfFusion.Merge(vecHits, ftsHits, _opt.RrfK);

            // Roll children up to parents, keeping the best child RRF per parent.
            var bestPerParent = new Dictionary<string, RetrievedChunk>(StringComparer.Ordinal);
            foreach (var hit in fused)
            {
                var parent = await index.GetParentAsync(hit.ChunkId, ct);
                if (parent is null) continue;

                var key = parent.Parent.ChunkId;
                if (bestPerParent.TryGetValue(key, out var existing) && existing.RrfScore >= hit.RrfScore)
                    continue;

                bestPerParent[key] = new RetrievedChunk(
                    Parent: parent.Parent,
                    Tier: index.Tier,
                    FileName: parent.FileName,
                    FullPath: parent.FullPath,
                    VecRank: hit.VecRank,
                    FtsRank: hit.FtsRank,
                    RrfScore: hit.RrfScore,
                    Score: hit.RrfScore);
            }
            rolled.AddRange(bestPerParent.Values);
        }

        // Merge tiers; sort by RRF desc, tie: engagement before global, then parent ordinal (D5A spirit).
        return rolled
            .OrderByDescending(r => r.RrfScore)
            .ThenBy(r => r.Tier == "engagement" ? 0 : 1)
            .ThenBy(r => r.Parent.Ordinal)
            .ThenBy(r => r.Parent.ChunkId, StringComparer.Ordinal)
            .Take(finalTopN)
            .ToList();
    }

    /// <summary>The tiers this retriever can actually search (an engagement index is always present;
    /// global only when configured).</summary>
    public IReadOnlyList<string> AvailableTiers => _indexes.Select(i => i.Tier).Distinct().ToList();
}
