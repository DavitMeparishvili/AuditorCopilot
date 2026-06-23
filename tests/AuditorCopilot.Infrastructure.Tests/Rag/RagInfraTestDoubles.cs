using AuditorCopilot.Core.Embeddings;
using AuditorCopilot.Core.Rag;

namespace AuditorCopilot.Infrastructure.Tests.Rag;

/// <summary>Configurable fake PDF extractor — no real PDF needed for unit tests.</summary>
public sealed class FakePdfExtractor(ExtractedDocument doc, PdfProbe? probe = null) : IPdfExtractor
{
    public PdfProbe Probe(string path) => probe ?? new PdfProbe(doc.PageCount, doc.Language, doc.HasTextLayer);
    public ExtractedDocument Extract(string path) => doc;
}

/// <summary>Deterministic bag-of-words embedder + tokenizer (whitespace word count) for Infra tests.</summary>
public sealed class FakeEmbedder : IEmbedder, ITokenizer
{
    public int Dimension => 32;
    public string ModelId => "fake-bow/32";
    public int CountTokens(string text) => Tok(text).Count;

    public EmbeddingResult Embed(string text)
    {
        var vec = new float[Dimension];
        var toks = Tok(text);
        foreach (var t in toks) vec[(int)((uint)t.GetHashCode() % Dimension)] += 1f;
        var norm = (float)Math.Sqrt(vec.Sum(x => (double)x * x));
        if (norm > 1e-9) for (var i = 0; i < vec.Length; i++) vec[i] /= norm;
        return new EmbeddingResult(vec, toks.Count, false);
    }

    public IReadOnlyList<EmbeddingResult> EmbedBatch(IReadOnlyList<string> texts) => texts.Select(Embed).ToList();

    static List<string> Tok(string t) =>
        (t ?? "").ToLowerInvariant().Split([' ', '\t', '\n', '\r'], StringSplitOptions.RemoveEmptyEntries).ToList();
}

public sealed class NoopIndexingNotifier : IIndexingNotifier
{
    public List<(string FileId, string Status)> Events { get; } = [];
    public Task IndexingStatusAsync(string fileId, string status, int? chunkCount, string? error, CancellationToken ct)
    {
        Events.Add((fileId, status));
        return Task.CompletedTask;
    }
}
