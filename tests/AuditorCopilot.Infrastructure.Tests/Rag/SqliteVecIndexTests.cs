using AuditorCopilot.Core.Rag;
using AuditorCopilot.Infrastructure.Rag;

namespace AuditorCopilot.Infrastructure.Tests.Rag;

public sealed class SqliteVecIndexTests : IDisposable
{
    readonly string _dir;
    readonly string _dbPath;

    public SqliteVecIndexTests()
    {
        _dir = Path.Combine(Path.GetTempPath(), "ac_idx_" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(_dir);
        _dbPath = Path.Combine(_dir, ".audit_index.db");
    }

    static DocumentIndexEntry Entry(string fileId, int chunkCount) =>
        new(fileId, "/x/lease.pdf", "lease.pdf", "hash", 6, "en", "engagement", "fake/32", chunkCount);

    static (List<Chunk> Chunks, float[][] Vecs) Sample()
    {
        var chunks = new List<Chunk>
        {
            new("p1", null, ChunkLevel.Parent, 0, 4, 4, [1,2,3,4], "4.2",
                "the lessee may terminate subject to an early-termination penalty of $12,000", 12),
            new("c1", "p1", ChunkLevel.Child, 0, 4, 4, [1,2,3,4], "4.2",
                "the lessee may terminate early-termination penalty of $12,000", 9),
            new("c2", "p1", ChunkLevel.Child, 1, 5, 5, null, "7.1",
                "rent is payable monthly in arrears", 6),
        };
        var vecs = new[] { new float[] { 1, 0, 0, 0 }, new float[] { 0, 1, 0, 0 } };
        return (chunks, vecs);
    }

    [Fact]
    public async Task Upsert_ThenVecAndFtsRoundTrip()
    {
        using var idx = new SqliteVecIndex(_dbPath, "engagement");
        var (chunks, vecs) = Sample();
        await idx.UpsertAsync(Entry("f1", chunks.Count), chunks, vecs, default);

        Assert.Equal(3, await idx.CountByFileAsync("f1", default));

        // Vec: query nearest to c1's vector [1,0,0,0] → c1 first.
        var vh = await idx.VecSearchAsync([1, 0, 0, 0], 10, default);
        Assert.Equal("c1", vh[0].ChunkId);

        // Fts: exact tokens recall the penalty child.
        var fh = await idx.FtsSearchAsync("penalty $12,000", 10, default);
        Assert.Contains(fh, h => h.ChunkId == "c1");
    }

    [Fact]
    public async Task GetParent_RollsChildUpToParent_WithFileInfo()
    {
        using var idx = new SqliteVecIndex(_dbPath, "engagement");
        var (chunks, vecs) = Sample();
        await idx.UpsertAsync(Entry("f1", chunks.Count), chunks, vecs, default);

        var parent = await idx.GetParentAsync("c1", default);
        Assert.NotNull(parent);
        Assert.Equal("p1", parent!.Parent.ChunkId);
        Assert.Equal("lease.pdf", parent.FileName);
        Assert.Equal(ChunkLevel.Parent, parent.Parent.Level);
    }

    [Fact]
    public async Task DeleteByFile_ClearsAllTables()
    {
        using var idx = new SqliteVecIndex(_dbPath, "engagement");
        var (chunks, vecs) = Sample();
        await idx.UpsertAsync(Entry("f1", chunks.Count), chunks, vecs, default);

        await idx.DeleteByFileAsync("f1", default);

        Assert.Equal(0, await idx.CountByFileAsync("f1", default));
        Assert.Empty(await idx.VecSearchAsync([1, 0, 0, 0], 10, default));
        Assert.Empty(await idx.FtsSearchAsync("penalty", 10, default));
    }

    [Fact]
    public async Task ReIndex_DeleteThenInsert_IsIdempotent()
    {
        using var idx = new SqliteVecIndex(_dbPath, "engagement");
        var (chunks, vecs) = Sample();
        await idx.UpsertAsync(Entry("f1", chunks.Count), chunks, vecs, default);
        await idx.UpsertAsync(Entry("f1", chunks.Count), chunks, vecs, default);   // re-index

        Assert.Equal(3, await idx.CountByFileAsync("f1", default));
        var vh = await idx.VecSearchAsync([1, 0, 0, 0], 10, default);
        Assert.Equal(2, vh.Count);   // exactly the two children, no duplicates
    }

    [Fact]
    public void Migration_IsIdempotent_OnReopen()
    {
        using (var idx = new SqliteVecIndex(_dbPath, "engagement")) { }
        // Re-opening the same file re-runs the migrator as a no-op (no throw).
        using var reopened = new SqliteVecIndex(_dbPath, "engagement");
        Assert.Equal("engagement", reopened.Tier);
    }

    [Fact]
    public async Task EngagementAndGlobal_AreIsolatedInSeparateFiles()
    {
        var globalPath = Path.Combine(_dir, ".global_index.db");
        using var eng = new SqliteVecIndex(_dbPath, "engagement");
        using var glob = new SqliteVecIndex(globalPath, "global");
        var (chunks, vecs) = Sample();
        await eng.UpsertAsync(Entry("f1", chunks.Count), chunks, vecs, default);

        Assert.Equal(3, await eng.CountByFileAsync("f1", default));
        Assert.Equal(0, await glob.CountByFileAsync("f1", default));   // not visible in the other file
    }

    public void Dispose() { try { Directory.Delete(_dir, true); } catch { /* ignore */ } }
}
