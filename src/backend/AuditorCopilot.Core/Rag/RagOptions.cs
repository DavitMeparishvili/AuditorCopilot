namespace AuditorCopilot.Core.Rag;

/// <summary>
/// Phase 4 RAG configuration (§4.11), bound from the "Rag" section. RAG tools are registered only
/// when <see cref="EmbeddingModelPath"/> is set, so non-RAG deployments are unaffected. Validation
/// happens on startup in Program.cs (fatal with the named key on a bad value).
/// </summary>
public sealed class RagOptions
{
    /// <summary>Path to <c>all-MiniLM-L6-v2.onnx</c>. Required to enable RAG; a sibling
    /// <c>vocab.txt</c> must exist alongside it. Null/empty → RAG disabled.</summary>
    public string? EmbeddingModelPath { get; set; }

    /// <summary>Child token budget = the model window (measured in tokens). 16–512, &gt; overlap.</summary>
    public int ChunkSize { get; set; } = 256;

    /// <summary>Child overlap tokens. ≥ 0 and &lt; <see cref="ChunkSize"/>.</summary>
    public int ChunkOverlap { get; set; } = 32;

    /// <summary>Directory backing the global tier. Absent → only the engagement tier is searched.</summary>
    public string? GlobalLibraryRoot { get; set; }

    /// <summary>Engagement-tier index DB file (D54). Default <c>{Engagement:RootPath}/.audit_index.db</c>.</summary>
    public string? EngagementIndexPath { get; set; }

    /// <summary>Global-tier index DB file (D54). Default <c>{GlobalLibraryRoot}/.global_index.db</c>.</summary>
    public string? GlobalIndexPath { get; set; }

    /// <summary>Per-leg candidate depth.</summary>
    public int VecTopK { get; set; } = 20;
    public int FtsTopK { get; set; } = 20;

    /// <summary>RRF constant (D5A). &gt; 0.</summary>
    public int RrfK { get; set; } = 60;

    /// <summary>Parents returned to the model, and the upper clamp for a tool's <c>top_n</c>.</summary>
    public int FinalTopN { get; set; } = 6;
    public int FinalTopNMax { get; set; } = 20;

    /// <summary>sqlite-vec <c>vec0</c> native extension path. When unresolved, the index uses the
    /// sanctioned managed brute-force cosine fallback (§9).</summary>
    public string? Vec0LibPath { get; set; }

    /// <summary>True when RAG is configured (a model path is present).</summary>
    public bool Enabled => !string.IsNullOrWhiteSpace(EmbeddingModelPath);
}
