namespace AuditorCopilot.Core.Embeddings;

/// <summary>
/// Local text → vector embedder (D52). Implemented in Infrastructure by <c>OnnxEmbedder</c>
/// (all-MiniLM-L6-v2, 384-dim, mean-pool + L2-normalize, 256-token truncation). Core sees only
/// this abstraction so <c>HybridRetriever</c> and the RAG tools are testable with a fake embedder.
/// No network — embedding is fully offline (§16.2).
/// </summary>
public interface IEmbedder
{
    /// <summary>Output dimensionality (384 for all-MiniLM-L6-v2).</summary>
    int Dimension { get; }

    /// <summary>Model identifier + dim for reproducibility, e.g. "all-MiniLM-L6-v2/384".</summary>
    string ModelId { get; }

    /// <summary>Embed a single text. Truncates at the model's token window (sets <c>Truncated</c>).</summary>
    EmbeddingResult Embed(string text);

    /// <summary>Embed a batch (padded for throughput). One result per input, in order.</summary>
    IReadOnlyList<EmbeddingResult> EmbedBatch(IReadOnlyList<string> texts);
}
