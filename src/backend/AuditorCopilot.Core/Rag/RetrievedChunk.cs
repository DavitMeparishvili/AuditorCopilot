namespace AuditorCopilot.Core.Rag;

/// <summary>
/// A parent chunk returned by <c>HybridRetriever</c> (§4.4): the parent text + file/page provenance,
/// the tier it came from, the per-leg ranks that produced it, and the fused RRF score.
/// </summary>
public sealed record RetrievedChunk(
    Chunk Parent,
    string Tier,
    string FileName,
    string FullPath,
    int? VecRank,
    int? FtsRank,
    double RrfScore,
    double Score);
