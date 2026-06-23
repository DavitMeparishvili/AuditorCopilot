using AuditorCopilot.Core.Normalization;
using AuditorCopilot.Core.Rag;
using AuditorCopilot.Infrastructure.Audit;
using AuditorCopilot.Infrastructure.DuckDb;
using AuditorCopilot.Infrastructure.Files;
using AuditorCopilot.Infrastructure.Rag;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace AuditorCopilot.Infrastructure.Tests.Rag;

public sealed class RagIndexingTests : IDisposable
{
    readonly string _root, _globalRoot, _dbPath, _engIndexPath, _globalIndexPath;
    readonly IOptions<AuditOptions> _auditOpts;
    readonly AuditStore _auditStore;
    readonly EmbeddingJobStore _jobStore;
    readonly SqlGuard _guard;
    readonly SchemaInspector _inspector;
    readonly RagOptions _rag;
    readonly FakeEmbedder _emb = new();

    public RagIndexingTests()
    {
        _root = Path.Combine(Path.GetTempPath(), "ac_rag_" + Guid.NewGuid().ToString("N")[..8]);
        _globalRoot = Path.Combine(_root, "global");
        Directory.CreateDirectory(_root);
        Directory.CreateDirectory(_globalRoot);
        _dbPath = Path.Combine(_root, "audit.db");
        _engIndexPath = Path.Combine(_root, ".audit_index.db");
        _globalIndexPath = Path.Combine(_globalRoot, ".global_index.db");

        _auditOpts = Options.Create(new AuditOptions { DbPath = _dbPath });
        new MigrationRunner(_auditOpts, NullLogger<MigrationRunner>.Instance).Apply();
        _auditStore = new AuditStore(_auditOpts, NullLogger<AuditStore>.Instance);
        _jobStore = new EmbeddingJobStore(_auditOpts);
        _guard = new SqlGuard(_root, 100_000);
        _inspector = new SchemaInspector(
            new DuckDbConnectionFactory(Options.Create(new DuckOptions()), new AccountingFormatNormalizer()), _guard);
        _rag = new RagOptions
        {
            EmbeddingModelPath = "x.onnx",   // marks RAG enabled; file not actually loaded by these tests
            EngagementIndexPath = _engIndexPath,
            GlobalIndexPath = _globalIndexPath,
            GlobalLibraryRoot = _globalRoot,
        };
    }

    static ExtractedDocument LeaseDoc(bool hasTextLayer = true) => new(
        [new ExtractedPage(4, string.Join('\n',
            "4.2 Early Termination",
            "the lessee may terminate this lease upon ninety days written notice subject to an early-termination penalty of $12,000"),
            [])],
        6, "en", hasTextLayer);

    SourceFileRegistry BuildRegistry(IPdfExtractor extractor) => new(
        _auditOpts, _guard, _inspector, Options.Create(new FilesOptions()), _auditStore,
        NullLogger<SourceFileRegistry>.Instance, extractor, _jobStore, Options.Create(_rag));

    IndexingService BuildIndexer(SourceFileRegistry registry, IPdfExtractor extractor, NoopIndexingNotifier notifier) => new(
        _jobStore, registry, extractor, _emb, _emb, _auditStore, notifier, Options.Create(_rag),
        NullLogger<IndexingService>.Instance);

    string WriteDummyPdf(string name, string? dir = null)
    {
        var p = Path.Combine(dir ?? _root, name);
        File.WriteAllText(p, "%PDF-1.4 dummy");
        return p;
    }

    // ── Registry: document registration ──

    [Fact]
    public void RegisterDocument_Engagement_QueuesJob()
    {
        var reg = BuildRegistry(new FakePdfExtractor(LeaseDoc()));
        var path = WriteDummyPdf("lease.pdf");

        var rec = reg.Register(path, "document", "engagement");

        Assert.Equal("document", rec.Kind);
        Assert.Equal("engagement", rec.Tier);
        Assert.Equal("queued", rec.IndexStatus);
        Assert.Single(_jobStore.ListJobs(), j => j.FileId == rec.Id && j.Status == "queued");
    }

    [Fact]
    public void RegisterDocument_Global_InsideRoot_Succeeds()
    {
        var reg = BuildRegistry(new FakePdfExtractor(LeaseDoc()));
        var path = WriteDummyPdf("policy.pdf", _globalRoot);

        var rec = reg.Register(path, "document", "global");
        Assert.Equal("global", rec.Tier);
    }

    [Fact]
    public void RegisterDocument_Global_OutsideRoot_Rejected()
    {
        var reg = BuildRegistry(new FakePdfExtractor(LeaseDoc()));
        var path = WriteDummyPdf("lease.pdf");   // under engagement root, NOT under global root
        Assert.Throws<UnauthorizedAccessException>(() => reg.Register(path, "document", "global"));
    }

    [Fact]
    public void RegisterDocument_NoTextLayer_NotIndexable_NoJob()
    {
        // Probe reports no text layer → registered but not indexable, no job enqueued.
        var reg = BuildRegistry(new FakePdfExtractor(LeaseDoc(hasTextLayer: false),
            new PdfProbe(6, "en", false)));
        var path = WriteDummyPdf("scanned.pdf");

        var rec = reg.Register(path, "document", "engagement");
        Assert.Equal("not_indexable", rec.IndexStatus);
        Assert.False(rec.HasTextLayer);
        Assert.Empty(_jobStore.ListJobs());
    }

    // ── IndexingService ──

    [Fact]
    public async Task ProcessNext_ReachesReady_WithChunks_AndAuditEntry()
    {
        var extractor = new FakePdfExtractor(LeaseDoc());
        var reg = BuildRegistry(extractor);
        var rec = reg.Register(WriteDummyPdf("lease.pdf"), "document", "engagement");
        var notifier = new NoopIndexingNotifier();
        var svc = BuildIndexer(reg, extractor, notifier);

        Assert.True(await svc.ProcessNextAsync(default));

        var job = _jobStore.ListJobs().Single(j => j.FileId == rec.Id);
        Assert.Equal("ready", job.Status);
        Assert.True(job.ChunkCount > 0);

        using var idx = new SqliteVecIndex(_engIndexPath, "engagement");
        Assert.True(await idx.CountByFileAsync(rec.Id, default) > 0);

        Assert.True(_auditStore.VerifyChain());
        Assert.Contains(notifier.Events, e => e.Status == "ready");
    }

    [Fact]
    public async Task FailedExtraction_MarksFailed_NoPartialIndex()
    {
        // Probe says indexable (job enqueued), but Extract reports no text layer → indexing fails.
        var extractor = new FakePdfExtractor(LeaseDoc(hasTextLayer: false), new PdfProbe(6, "en", true));
        var reg = BuildRegistry(extractor);
        var rec = reg.Register(WriteDummyPdf("bad.pdf"), "document", "engagement");
        var svc = BuildIndexer(reg, extractor, new NoopIndexingNotifier());

        await svc.ProcessNextAsync(default);

        var job = _jobStore.ListJobs().Single(j => j.FileId == rec.Id);
        Assert.Equal("failed", job.Status);
        Assert.False(string.IsNullOrEmpty(job.Error));

        using var idx = new SqliteVecIndex(_engIndexPath, "engagement");
        Assert.Equal(0, await idx.CountByFileAsync(rec.Id, default));
    }

    [Fact]
    public async Task SingleFlight_TwoQueuedJobs_RunSequentially()
    {
        var extractor = new FakePdfExtractor(LeaseDoc());
        var reg = BuildRegistry(extractor);
        reg.Register(WriteDummyPdf("lease1.pdf"), "document", "engagement");
        reg.Register(WriteDummyPdf("lease2.pdf"), "document", "engagement");
        var svc = BuildIndexer(reg, extractor, new NoopIndexingNotifier());

        Assert.True(await svc.ProcessNextAsync(default));
        Assert.True(await svc.ProcessNextAsync(default));
        Assert.False(await svc.ProcessNextAsync(default));   // queue drained

        Assert.All(_jobStore.ListJobs(), j => Assert.Equal("ready", j.Status));
    }

    [Fact]
    public async Task Cancellation_ResetsInFlightToQueued()
    {
        var extractor = new FakePdfExtractor(LeaseDoc());
        var reg = BuildRegistry(extractor);
        var rec = reg.Register(WriteDummyPdf("lease.pdf"), "document", "engagement");
        var svc = BuildIndexer(reg, extractor, new NoopIndexingNotifier());

        using var cts = new CancellationTokenSource();
        cts.Cancel();
        await Assert.ThrowsAsync<OperationCanceledException>(() => svc.ProcessNextAsync(cts.Token));

        var job = _jobStore.ListJobs().Single(j => j.FileId == rec.Id);
        Assert.Equal("queued", job.Status);
    }

    public void Dispose()
    {
        _auditStore.Dispose();
        _jobStore.Dispose();
        try { Directory.Delete(_root, true); } catch { /* ignore */ }
    }
}
