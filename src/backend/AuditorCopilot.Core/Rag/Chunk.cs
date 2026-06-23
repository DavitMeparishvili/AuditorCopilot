namespace AuditorCopilot.Core.Rag;

/// <summary>'parent' (clause/section, stored + cited) vs 'child' (window-sized, embedded + FTS-indexed).</summary>
public enum ChunkLevel { Parent, Child }

/// <summary>
/// A unit of indexed text (§4.3, D53 small-to-big). Parents are whole clauses/sections; children are
/// window-sized sub-splits of a parent. Only children are embedded + FTS-indexed; parents are
/// returned and cited. The extractor does not know the file id — it is assigned at index time.
/// </summary>
public sealed record Chunk(
    string ChunkId,
    string? ParentId,
    ChunkLevel Level,
    int Ordinal,
    int PageStart,
    int PageEnd,
    double[]? Bbox,
    string? Heading,
    string Text,
    int TokenCount)
{
    public string LevelString => Level == ChunkLevel.Parent ? "parent" : "child";
}
