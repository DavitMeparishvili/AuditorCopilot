using AuditorCopilot.Core.Rag;
using AuditorCopilot.Infrastructure.Rag;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace AuditorCopilot.Infrastructure.Tests.Rag;

/// <summary>
/// Live embedder contract tests (D52/D5C). Gated on the all-MiniLM-L6-v2 ONNX model + vocab.txt being
/// available locally (path via the <c>AUDITORCOPILOT_TEST_ONNX_MODEL</c> env var). The ~90 MB model is
/// not committed; in CI it is restored to a fixed image (ADR-004). When the asset is absent these tests
/// no-op so the suite stays green on machines without it — the deterministic logic (chunking, RRF,
/// retrieval, citation-or-refuse) is covered by the fake-embedder tests above.
/// </summary>
public sealed class OnnxEmbedderTests
{
    static OnnxEmbedder? TryLoad()
    {
        var path = Environment.GetEnvironmentVariable("AUDITORCOPILOT_TEST_ONNX_MODEL");
        if (string.IsNullOrWhiteSpace(path) || !File.Exists(path)) return null;
        return new OnnxEmbedder(Options.Create(new RagOptions { EmbeddingModelPath = path }),
            NullLogger<OnnxEmbedder>.Instance);
    }

    [Fact]
    public void Embed_ProducesUnitNorm384Vector()
    {
        using var emb = TryLoad();
        if (emb is null) return; // asset absent — skip

        Assert.Equal(384, emb.Dimension);
        var r = emb.Embed("the lessee may terminate this lease");
        Assert.Equal(384, r.Vector.Length);
        var norm = Math.Sqrt(r.Vector.Sum(x => (double)x * x));
        Assert.InRange(norm, 1.0 - 1e-3, 1.0 + 1e-3);
    }

    [Fact]
    public void LongInput_IsTruncatedAtWindow()
    {
        using var emb = TryLoad();
        if (emb is null) return;
        var longText = string.Join(' ', Enumerable.Range(0, 1000).Select(i => "word" + i));
        Assert.True(emb.Embed(longText).Truncated);
    }

    [Fact]
    public void SimilarParagraphs_OutrankUnrelated_WithinTolerance()
    {
        using var emb = TryLoad();
        if (emb is null) return;
        var a = emb.Embed("the tenant may end the lease early with notice").Vector;
        var related = emb.Embed("the lessee can terminate the lease upon written notice").Vector;
        var unrelated = emb.Embed("the quarterly revenue increased due to seasonal demand").Vector;
        Assert.True(Cos(a, related) > Cos(a, unrelated));
    }

    [Fact]
    public void BatchEqualsPerItem_WithinTolerance()
    {
        using var emb = TryLoad();
        if (emb is null) return;
        string[] texts = ["alpha beta gamma", "delta epsilon zeta"];
        var batch = emb.EmbedBatch(texts);
        for (var i = 0; i < texts.Length; i++)
        {
            var single = emb.Embed(texts[i]).Vector;
            for (var d = 0; d < single.Length; d++)
                Assert.InRange(batch[i].Vector[d] - single[d], -1e-4f, 1e-4f);
        }
    }

    static double Cos(float[] a, float[] b)
    {
        double dot = 0; for (var i = 0; i < a.Length; i++) dot += (double)a[i] * b[i]; return dot;
    }
}
