using AuditorCopilot.Backend.Api;
using AuditorCopilot.Backend.Hubs;
using AuditorCopilot.Core.Normalization;
using AuditorCopilot.Core.Rag;
using AuditorCopilot.Infrastructure.Audit;
using AuditorCopilot.Infrastructure.DuckDb;
using AuditorCopilot.Infrastructure.Files;
using AuditorCopilot.Infrastructure.Rag;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace AuditorCopilot.Backend.Tests;

public sealed class Phase4ControllerTests : IDisposable
{
    sealed class FakePdf : IPdfExtractor
    {
        public PdfProbe Probe(string path) => new(6, "en", true);
        public ExtractedDocument Extract(string path) =>
            new([new ExtractedPage(1, "4.2 Early Termination\nthe lessee may terminate", [])], 6, "en", true);
    }

    readonly string _root, _globalRoot;
    readonly AuditStore _audit;
    readonly EmbeddingJobStore _jobStore;
    readonly SourceFileRegistry _registry;

    public Phase4ControllerTests()
    {
        _root = Path.Combine(Path.GetTempPath(), "ac_p4_" + Guid.NewGuid().ToString("N")[..8]);
        _globalRoot = Path.Combine(_root, "global");
        Directory.CreateDirectory(_root);
        Directory.CreateDirectory(_globalRoot);
        var auditOpts = Options.Create(new AuditOptions { DbPath = Path.Combine(_root, "audit.db") });
        new MigrationRunner(auditOpts, NullLogger<MigrationRunner>.Instance).Apply();
        _audit = new AuditStore(auditOpts, NullLogger<AuditStore>.Instance);
        _jobStore = new EmbeddingJobStore(auditOpts);
        var guard = new SqlGuard(_root, 100_000);
        var factory = new DuckDbConnectionFactory(Options.Create(new DuckOptions()), new AccountingFormatNormalizer());
        var inspector = new SchemaInspector(factory, guard);
        var rag = Options.Create(new RagOptions { EmbeddingModelPath = "x.onnx", GlobalLibraryRoot = _globalRoot });
        _registry = new SourceFileRegistry(auditOpts, guard, inspector, Options.Create(new FilesOptions()),
            _audit, NullLogger<SourceFileRegistry>.Instance, new FakePdf(), _jobStore, rag);
    }

    FilesController Files(FakeHubContext hub) => new(_registry, _jobStore, hub, NullLogger<FilesController>.Instance);

    string WritePdf(string name, string? dir = null)
    {
        var p = Path.Combine(dir ?? _root, name);
        File.WriteAllText(p, "%PDF-1.4");
        return p;
    }

    [Fact]
    public async Task RegisterDocument_Engagement_Returns200_QueuedAndEmitsIndexingStatus()
    {
        var hub = new FakeHubContext();
        var result = await Files(hub).Register(new RegisterFileRequest
        {
            FilePath = WritePdf("lease.pdf"), Kind = "document", Tier = "engagement",
        });

        Assert.IsType<OkObjectResult>(result);
        Assert.Contains(hub.Sent, s => s.Method == SessionHubEvents.IndexingStatus);
        Assert.Single(_jobStore.ListJobs(), j => j.Status == "queued");
    }

    [Fact]
    public async Task RegisterDocument_Global_WithoutRoot_Returns400()
    {
        // A registry whose RagOptions has no GlobalLibraryRoot → global registration rejected.
        var auditOpts = Options.Create(new AuditOptions { DbPath = Path.Combine(_root, "audit.db") });
        var guard = new SqlGuard(_root, 100_000);
        var inspector = new SchemaInspector(
            new DuckDbConnectionFactory(Options.Create(new DuckOptions()), new AccountingFormatNormalizer()), guard);
        using var reg = new SourceFileRegistry(auditOpts, guard, inspector, Options.Create(new FilesOptions()),
            _audit, NullLogger<SourceFileRegistry>.Instance, new FakePdf(), _jobStore,
            Options.Create(new RagOptions { EmbeddingModelPath = "x.onnx" }));
        var files = new FilesController(reg, _jobStore, new FakeHubContext(), NullLogger<FilesController>.Instance);

        var result = await files.Register(new RegisterFileRequest
        {
            FilePath = WritePdf("g.pdf"), Kind = "document", Tier = "global",
        });
        Assert.IsType<BadRequestObjectResult>(result);
    }

    [Fact]
    public async Task Reindex_Document_ReEnqueues()
    {
        var rec = _registry.Register(WritePdf("lease.pdf"), "document", "engagement");
        var hub = new FakeHubContext();
        var result = await Files(hub).Reindex(rec.Id);
        Assert.IsType<AcceptedResult>(result);
        Assert.Equal(2, _jobStore.ListJobs().Count(j => j.FileId == rec.Id)); // initial + reindex
    }

    [Fact]
    public async Task Reindex_Unknown_Returns404()
    {
        var result = await Files(new FakeHubContext()).Reindex("nope");
        Assert.IsType<NotFoundObjectResult>(result);
    }

    [Fact]
    public async Task Reindex_NonDocument_Returns400()
    {
        var ledger = Path.Combine(_root, "ledger.csv");
        File.WriteAllText(ledger, "reference,amount\nR1,1\n");
        var rec = _registry.Register(ledger, "ledger");
        var result = await Files(new FakeHubContext()).Reindex(rec.Id);
        Assert.IsType<BadRequestObjectResult>(result);
    }

    [Fact]
    public void IndexJobs_ListsQueueState()
    {
        _registry.Register(WritePdf("lease.pdf"), "document", "engagement");
        var result = new IndexController(_jobStore).Jobs();
        var ok = Assert.IsType<OkObjectResult>(result);
        Assert.NotNull(ok.Value);
    }

    public void Dispose()
    {
        _registry.Dispose();
        _jobStore.Dispose();
        _audit.Dispose();
        try { Directory.Delete(_root, true); } catch { /* ignore */ }
    }
}
