using AuditorCopilot.Core.Embeddings;
using AuditorCopilot.Core.Rag;

namespace AuditorCopilot.Core.Tests.Rag;

/// <summary>Deterministic bag-of-words embedder for retrieval tests: texts sharing words get a higher
/// cosine. Doubles as the <see cref="ITokenizer"/> (whitespace word count) so SubChunker counts the same
/// units it embeds. No floats are asserted exactly (D5C); tests assert ordering/recall.</summary>
public sealed class FakeEmbedder : IEmbedder, ITokenizer
{
    public int Dimension => 64;
    public string ModelId => "fake-bow/64";

    public int CountTokens(string text) => Tokenize(text).Count;

    public EmbeddingResult Embed(string text)
    {
        var vec = new float[Dimension];
        var toks = Tokenize(text);
        foreach (var t in toks)
            vec[(int)((uint)t.GetHashCode() % Dimension)] += 1f;
        var norm = (float)Math.Sqrt(vec.Sum(x => (double)x * x));
        if (norm > 1e-9) for (var i = 0; i < vec.Length; i++) vec[i] /= norm;
        return new EmbeddingResult(vec, toks.Count, false);
    }

    public IReadOnlyList<EmbeddingResult> EmbedBatch(IReadOnlyList<string> texts) =>
        texts.Select(Embed).ToList();

    static List<string> Tokenize(string text) =>
        (text ?? "").ToLowerInvariant()
            .Split([' ', '\t', '\n', '\r'], StringSplitOptions.RemoveEmptyEntries).ToList();
}

/// <summary>A token counter where one whitespace word == one token (for chunking tests).</summary>
public sealed class WordTokenizer : ITokenizer
{
    public int CountTokens(string text) =>
        (text ?? "").Split([' ', '\t', '\n', '\r'], StringSplitOptions.RemoveEmptyEntries).Length;
}

/// <summary>In-memory <see cref="IDocumentIndex"/> for HybridRetriever/tool tests: cosine over stored
/// child vectors for the vec leg, token-overlap for the FTS leg, parent rollup via parent_id.</summary>
public sealed class InMemoryDocumentIndex(string tier) : IDocumentIndex
{
    readonly Dictionary<string, Chunk> _chunks = new(StringComparer.Ordinal);
    readonly Dictionary<string, string> _fileOf = new(StringComparer.Ordinal);   // chunkId → fileId
    readonly Dictionary<string, float[]> _vectors = new(StringComparer.Ordinal);  // child vectors
    readonly Dictionary<string, (string Name, string Path)> _files = new(StringComparer.Ordinal);

    public string Tier => tier;

    public Task UpsertAsync(DocumentIndexEntry file, IReadOnlyList<Chunk> chunks, float[][] childVectors, CancellationToken ct)
    {
        _files[file.FileId] = (file.FileName, file.FilePath);
        var ci = 0;
        foreach (var c in chunks)
        {
            _chunks[c.ChunkId] = c;
            _fileOf[c.ChunkId] = file.FileId;
            if (c.Level == ChunkLevel.Child)
                _vectors[c.ChunkId] = ci < childVectors.Length ? childVectors[ci++] : [];
        }
        return Task.CompletedTask;
    }

    public Task DeleteByFileAsync(string fileId, CancellationToken ct)
    {
        foreach (var id in _chunks.Where(kv => _fileOf.GetValueOrDefault(kv.Key) == fileId).Select(kv => kv.Key).ToList())
        {
            _chunks.Remove(id); _fileOf.Remove(id); _vectors.Remove(id);
        }
        _files.Remove(fileId);
        return Task.CompletedTask;
    }

    public Task<int> CountByFileAsync(string fileId, CancellationToken ct) =>
        Task.FromResult(_fileOf.Count(kv => kv.Value == fileId));

    public Task<IReadOnlyList<RawHit>> VecSearchAsync(float[] queryVec, int k, CancellationToken ct)
    {
        IReadOnlyList<RawHit> hits = _vectors
            .Select(kv => new RawHit(kv.Key, Dot(queryVec, kv.Value)))
            .OrderByDescending(h => h.Score)
            .ThenBy(h => h.ChunkId, StringComparer.Ordinal)
            .Take(k).ToList();
        return Task.FromResult(hits);
    }

    public Task<IReadOnlyList<RawHit>> FtsSearchAsync(string queryText, int k, CancellationToken ct)
    {
        var qToks = queryText.ToLowerInvariant().Split([' ', '\t', '\n', '\r', '.', ',', '(', ')', '$'],
            StringSplitOptions.RemoveEmptyEntries).ToHashSet();
        IReadOnlyList<RawHit> hits = _chunks.Values
            .Where(c => c.Level == ChunkLevel.Child)
            .Select(c =>
            {
                var cToks = c.Text.ToLowerInvariant().Split([' ', '\t', '\n', '\r', '.', ',', '(', ')', '$'],
                    StringSplitOptions.RemoveEmptyEntries).ToHashSet();
                return new RawHit(c.ChunkId, qToks.Count(cToks.Contains));
            })
            .Where(h => h.Score > 0)
            .OrderByDescending(h => h.Score)
            .ThenBy(h => h.ChunkId, StringComparer.Ordinal)
            .Take(k).ToList();
        return Task.FromResult(hits);
    }

    public Task<ParentResult?> GetParentAsync(string childChunkId, CancellationToken ct)
    {
        if (!_chunks.TryGetValue(childChunkId, out var child)) return Task.FromResult<ParentResult?>(null);
        var parentId = child.Level == ChunkLevel.Parent ? child.ChunkId : child.ParentId ?? child.ChunkId;
        if (!_chunks.TryGetValue(parentId, out var parent)) return Task.FromResult<ParentResult?>(null);
        var file = _files.GetValueOrDefault(_fileOf.GetValueOrDefault(parentId, ""));
        return Task.FromResult<ParentResult?>(new ParentResult(parent, file.Name, file.Path));
    }

    static double Dot(float[] a, float[] b)
    {
        if (a.Length != b.Length) return 0;
        double s = 0; for (var i = 0; i < a.Length; i++) s += (double)a[i] * b[i]; return s;
    }
}
