using AuditorCopilot.Core.Rag;
using Microsoft.Extensions.Options;

namespace AuditorCopilot.Core.Tests.Rag;

public sealed class HybridRetrieverTests
{
    readonly FakeEmbedder _emb = new();

    static async Task IndexAsync(InMemoryDocumentIndex idx, FakeEmbedder emb, string fileId, string fileName,
        params (string Id, string Text)[] parents)
    {
        var chunks = new List<Chunk>();
        var vecs = new List<float[]>();
        for (var i = 0; i < parents.Length; i++)
        {
            var (id, text) = parents[i];
            chunks.Add(new Chunk(id, null, ChunkLevel.Parent, i, 1, 1, null, null, text, emb.CountTokens(text)));
            chunks.Add(new Chunk(id + "-c", id, ChunkLevel.Child, 0, 1, 1, null, null, text, emb.CountTokens(text)));
            vecs.Add(emb.Embed(text).Vector);
        }
        await idx.UpsertAsync(
            new DocumentIndexEntry(fileId, "/x/" + fileName, fileName, "h", 1, "en", idx.Tier, emb.ModelId, chunks.Count),
            chunks, vecs.ToArray(), CancellationToken.None);
    }

    HybridRetriever Retriever(params IDocumentIndex[] idxs) =>
        new(_emb, idxs, Options.Create(new RagOptions()));

    [Fact]
    public async Task LabeledQuestion_RetrievesExpectedParentInTopN()
    {
        var idx = new InMemoryDocumentIndex("engagement");
        await IndexAsync(idx, _emb, "f1", "lease.pdf",
            ("c1", "the lessee may terminate this lease upon ninety days written notice penalty 12000"),
            ("c2", "rent is payable monthly in arrears"),
            ("c3", "the premises shall be kept in good repair condition"));

        var results = await Retriever(idx).SearchAsync("can the tenant terminate the lease early", null, "any", default);

        Assert.Contains(results, r => r.Parent.ChunkId == "c1");
        Assert.Equal("lease.pdf", results.First(r => r.Parent.ChunkId == "c1").FileName);
    }

    [Fact]
    public async Task ExactTokenQuery_RecalledViaFtsLeg()
    {
        var idx = new InMemoryDocumentIndex("engagement");
        await IndexAsync(idx, _emb, "f1", "lease.pdf",
            ("c1", "the lessee may terminate subject to an early-termination penalty of 12000"),
            ("c2", "rent is payable monthly in arrears"));

        var results = await Retriever(idx).SearchAsync("penalty 12000", null, "any", default);
        Assert.Equal("c1", results[0].Parent.ChunkId);
    }

    [Fact]
    public async Task TwoTiers_BothSearched_AndTierTagged()
    {
        var eng = new InMemoryDocumentIndex("engagement");
        var glob = new InMemoryDocumentIndex("global");
        await IndexAsync(eng, _emb, "f1", "lease.pdf",
            ("e1", "the lessee may terminate this lease early with notice"));
        await IndexAsync(glob, _emb, "f2", "ifrs16_policy.pdf",
            ("g1", "a lessee break option is reassessed when the lease term changes"));

        var results = await Retriever(eng, glob).SearchAsync("lessee break option terminate lease", null, "any", default);

        Assert.Contains(results, r => r.Tier == "engagement");
        Assert.Contains(results, r => r.Tier == "global");
    }

    [Fact]
    public async Task TierFilter_RestrictsToOneTier()
    {
        var eng = new InMemoryDocumentIndex("engagement");
        var glob = new InMemoryDocumentIndex("global");
        await IndexAsync(eng, _emb, "f1", "lease.pdf", ("e1", "terminate the lease early"));
        await IndexAsync(glob, _emb, "f2", "policy.pdf", ("g1", "terminate the lease early per policy"));

        var results = await Retriever(eng, glob).SearchAsync("terminate lease", null, "global", default);
        Assert.All(results, r => Assert.Equal("global", r.Tier));
    }

    [Fact]
    public async Task Rollup_ProducesNoDuplicateParents()
    {
        // A parent with two children both matching must roll up to a single parent.
        var idx = new InMemoryDocumentIndex("engagement");
        var text = "the lessee may terminate the lease early";
        var chunks = new List<Chunk>
        {
            new("p1", null, ChunkLevel.Parent, 0, 1, 1, null, "4.2", text, _emb.CountTokens(text)),
            new("p1-a", "p1", ChunkLevel.Child, 0, 1, 1, null, "4.2", "the lessee may terminate", 4),
            new("p1-b", "p1", ChunkLevel.Child, 1, 1, 1, null, "4.2", "terminate the lease early", 4),
        };
        await idx.UpsertAsync(new DocumentIndexEntry("f1", "/x/lease.pdf", "lease.pdf", "h", 1, "en", "engagement", _emb.ModelId, 3),
            chunks, [_emb.Embed("the lessee may terminate").Vector, _emb.Embed("terminate the lease early").Vector], default);

        var results = await Retriever(idx).SearchAsync("terminate lease early", null, "any", default);
        Assert.Single(results, r => r.Parent.ChunkId == "p1");
    }

    [Fact]
    public async Task TopN_IsClampedToMax()
    {
        var idx = new InMemoryDocumentIndex("engagement");
        await IndexAsync(idx, _emb, "f1", "lease.pdf", ("c1", "terminate lease"));
        var results = await Retriever(idx).SearchAsync("terminate lease", topN: 999, "any", default);
        Assert.True(results.Count <= new RagOptions().FinalTopNMax);
    }
}
