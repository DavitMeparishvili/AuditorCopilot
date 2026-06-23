using System.Text.RegularExpressions;
using AuditorCopilot.Core.Embeddings;

namespace AuditorCopilot.Core.Rag;

/// <summary>
/// Splits each parent into <b>children</b> sized to fit the embedding window (D53, §4.3): target
/// <c>ChunkSize</c> tokens with <c>ChunkOverlap</c> overlap, counted with the SAME tokenizer the
/// embedder uses so "fits the window" is exact. A parent shorter than the window yields exactly one
/// child equal to the parent. Children inherit the parent's page span + bbox.
/// </summary>
public sealed class SubChunker(ITokenizer tokenizer, int chunkSize = 256, int chunkOverlap = 32)
{
    static readonly Regex Whitespace = new(@"\s+", RegexOptions.Compiled);

    readonly int _chunkSize = chunkSize > 0 ? chunkSize : throw new ArgumentOutOfRangeException(nameof(chunkSize));
    readonly int _overlap = chunkOverlap >= 0 && chunkOverlap < chunkSize
        ? chunkOverlap
        : throw new ArgumentOutOfRangeException(nameof(chunkOverlap), "overlap must be ≥ 0 and < chunkSize");

    /// <summary>Returns the children for one parent (≥ 1), in order, each with ParentId set.</summary>
    public IReadOnlyList<Chunk> Split(Chunk parent)
    {
        if (parent.Level != ChunkLevel.Parent)
            throw new ArgumentException("SubChunker expects a parent chunk", nameof(parent));

        // Short parent → single child identical to the parent (D53).
        if (tokenizer.CountTokens(parent.Text) <= _chunkSize)
            return [Child(parent, parent.Text, 0)];

        var words = Whitespace.Split(parent.Text.Trim()).Where(w => w.Length > 0).ToArray();
        var children = new List<Chunk>();
        var ordinal = 0;
        var start = 0;

        while (start < words.Length)
        {
            // Grow the window word-by-word until one more word would exceed the token budget.
            var end = start;
            while (end < words.Length)
            {
                var candidate = string.Join(' ', words[start..(end + 1)]);
                if (tokenizer.CountTokens(candidate) > _chunkSize)
                {
                    // Always include at least one word (degenerate over-long single word).
                    if (end == start) end++;
                    break;
                }
                end++;
            }

            var text = string.Join(' ', words[start..end]);
            children.Add(Child(parent, text, ordinal++));

            if (end >= words.Length) break;

            // Back up by ~overlap tokens worth of words for the next window; guarantee progress.
            var nextStart = BackUp(words, end, _overlap);
            start = Math.Max(nextStart, start + 1);
        }

        return children;
    }

    /// <summary>Walks back from <paramref name="end"/> accumulating word tokens until ≈overlap tokens.</summary>
    int BackUp(string[] words, int end, int overlap)
    {
        if (overlap <= 0) return end;
        var i = end;
        var acc = 0;
        while (i > 0 && acc < overlap)
        {
            acc += Math.Max(1, tokenizer.CountTokens(words[i - 1]));
            i--;
        }
        return i;
    }

    Chunk Child(Chunk parent, string text, int ordinal) => new(
        ChunkId: Guid.NewGuid().ToString(),
        ParentId: parent.ChunkId,
        Level: ChunkLevel.Child,
        Ordinal: ordinal,
        PageStart: parent.PageStart,
        PageEnd: parent.PageEnd,
        Bbox: parent.Bbox,
        Heading: parent.Heading,
        Text: text,
        TokenCount: tokenizer.CountTokens(text));
}
