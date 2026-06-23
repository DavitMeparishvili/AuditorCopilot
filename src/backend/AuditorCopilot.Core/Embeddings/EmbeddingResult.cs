namespace AuditorCopilot.Core.Embeddings;

/// <summary>
/// The result of embedding one text: the L2-normalized vector, the token count it tokenized to,
/// and whether it was truncated at the model's token window (D52 — the 256-token cap is why we
/// sub-chunk, D53).
/// </summary>
public sealed record EmbeddingResult(float[] Vector, int TokenCount, bool Truncated);
