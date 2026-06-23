namespace AuditorCopilot.Core.Rag;

/// <summary>
/// Per-scope vector + keyword store (D54). Implemented in Infrastructure by <c>SqliteVecIndex</c>
/// (sqlite-vec <c>vec0</c> when available, otherwise a managed brute-force cosine scan + FTS5 — the
/// sanctioned v1 fallback, §9). Each index instance is bound to exactly one tier and one DB file
/// (engagement <c>.audit_index.db</c> or global <c>.global_index.db</c>). Opened read-only for search (D59).
/// </summary>
public interface IDocumentIndex
{
    /// <summary>The tier this index serves: "engagement" | "global".</summary>
    string Tier { get; }

    /// <summary>Re-index = delete-then-insert (D56): caller deletes by file first. Inserts the file
    /// row + all chunks; embeds only children (<paramref name="childVectors"/> aligned to the child
    /// chunks in order).</summary>
    Task UpsertAsync(DocumentIndexEntry file, IReadOnlyList<Chunk> chunks, float[][] childVectors, CancellationToken ct);

    /// <summary>Clears document_files/document_chunks/vec/fts rows for a file id (idempotent).</summary>
    Task DeleteByFileAsync(string fileId, CancellationToken ct);

    /// <summary>Number of chunks currently indexed for a file (0 if none).</summary>
    Task<int> CountByFileAsync(string fileId, CancellationToken ct);

    /// <summary>Child hits nearest to the query vector by cosine, best-first (≤ <paramref name="k"/>).</summary>
    Task<IReadOnlyList<RawHit>> VecSearchAsync(float[] queryVec, int k, CancellationToken ct);

    /// <summary>Child hits by FTS5/BM25 (catches exact tokens: clause numbers, amounts, entities), best-first.</summary>
    Task<IReadOnlyList<RawHit>> FtsSearchAsync(string queryText, int k, CancellationToken ct);

    /// <summary>Small-to-big rollup: the parent of a child chunk, with the owning file's name + path.
    /// Returns null if the child or its parent is unknown.</summary>
    Task<ParentResult?> GetParentAsync(string childChunkId, CancellationToken ct);
}

/// <summary>A document_files row to upsert (mirrors source_files.id; embed_model for reproducibility).</summary>
public sealed record DocumentIndexEntry(
    string FileId,
    string FilePath,
    string FileName,
    string ContentHash,
    int PageCount,
    string Language,
    string Tier,
    string EmbedModel,
    int ChunkCount);

/// <summary>A single search-leg hit: the child chunk id and its raw leg score (cosine sim or bm25).
/// Lists are returned best-first; RRF uses position, not the raw score.</summary>
public sealed record RawHit(string ChunkId, double Score);

/// <summary>The rolled-up parent chunk plus the file it belongs to (for citation rendering).</summary>
public sealed record ParentResult(Chunk Parent, string FileName, string FullPath);
