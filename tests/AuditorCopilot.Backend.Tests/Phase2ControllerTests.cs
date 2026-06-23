using AuditorCopilot.Backend.Api;
using AuditorCopilot.Backend.Hubs;
using AuditorCopilot.Core.Normalization;
using AuditorCopilot.Core.Reconciliation;
using AuditorCopilot.Infrastructure.Audit;
using AuditorCopilot.Infrastructure.DuckDb;
using AuditorCopilot.Infrastructure.Files;
using AuditorCopilot.Infrastructure.Rag;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace AuditorCopilot.Backend.Tests;

public sealed class Phase2ControllerTests : IDisposable
{
    readonly string _root;
    readonly AuditStore _audit;
    readonly SourceFileRegistry _registry;
    readonly EmbeddingJobStore _jobStore;

    public Phase2ControllerTests()
    {
        _root = Path.Combine(Path.GetTempPath(), "ac_api_" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(_root);
        var dbPath = Path.Combine(_root, "audit.db");
        var auditOpts = Options.Create(new AuditOptions { DbPath = dbPath });

        _audit = new AuditStore(auditOpts, NullLogger<AuditStore>.Instance);
        new MigrationRunner(auditOpts, NullLogger<MigrationRunner>.Instance).Apply();

        var guard = new SqlGuard(_root, 100_000);
        var factory = new DuckDbConnectionFactory(Options.Create(new DuckOptions()), new AccountingFormatNormalizer());
        var inspector = new SchemaInspector(factory, guard);
        _registry = new SourceFileRegistry(auditOpts, guard, inspector,
            Options.Create(new FilesOptions()), _audit, NullLogger<SourceFileRegistry>.Instance);
        _jobStore = new EmbeddingJobStore(auditOpts);
    }

    string WriteCsv(string name, string content)
    {
        var p = Path.Combine(_root, name);
        File.WriteAllText(p, content);
        return p;
    }

    FilesController Files(FakeHubContext hub) =>
        new(_registry, _jobStore, hub, NullLogger<FilesController>.Instance);

    // ── FilesController ──

    [Fact]
    public async Task PostInsideRoot_Returns200AndEmitsEvent()
    {
        var hub = new FakeHubContext();
        var path = WriteCsv("ledger.csv", "reference,amount\nR1,1\n");
        var result = await Files(hub).Register(new RegisterFileRequest { FilePath = path, Kind = "ledger" });
        Assert.IsType<OkObjectResult>(result);
        Assert.Contains(hub.Sent, s => s.Method == SessionHubEvents.FileRegistered);
    }

    [Fact]
    public async Task PostOutsideRoot_Returns400Validation()
    {
        var hub = new FakeHubContext();
        var outside = Path.Combine(Path.GetTempPath(), "ac_out_" + Guid.NewGuid().ToString("N")[..6] + ".csv");
        File.WriteAllText(outside, "a\n1\n");
        try
        {
            var result = await Files(hub).Register(new RegisterFileRequest { FilePath = outside, Kind = "ledger" });
            var bad = Assert.IsType<BadRequestObjectResult>(result);
            Assert.Contains("VALIDATION", System.Text.Json.JsonSerializer.Serialize(bad.Value));
        }
        finally { File.Delete(outside); }
    }

    [Fact]
    public void Get_ReturnsStaleness()
    {
        var hub = new FakeHubContext();
        var path = WriteCsv("bank.csv", "reference,amount\nR1,1\n");
        _registry.Register(path, "bank");
        File.WriteAllText(path, "reference,amount\nR1,2\n");   // modify → stale

        var ok = Assert.IsType<OkObjectResult>(Files(hub).List());
        var json = System.Text.Json.JsonSerializer.Serialize(ok.Value);
        Assert.Contains("\"is_stale\":true", json);
    }

    [Fact]
    public async Task Delete_KnownAndUnknown()
    {
        var hub = new FakeHubContext();
        var path = WriteCsv("ledger.csv", "reference,amount\nR1,1\n");
        var rec = _registry.Register(path, "ledger");

        Assert.IsType<NoContentResult>(await Files(hub).Remove(rec.Id));
        Assert.Contains(hub.Sent, s => s.Method == SessionHubEvents.FileRemoved);
        Assert.IsType<NotFoundObjectResult>(await Files(hub).Remove("does-not-exist"));
    }

    // ── ReconciliationController ──

    ReconciliationController Recon(FakeHubContext hub, decimal? materiality = null)
    {
        var guard = new SqlGuard(_root, 100_000);
        var factory = new DuckDbConnectionFactory(Options.Create(new DuckOptions()), new AccountingFormatNormalizer());
        var engine = new TieOutEngine(new DuckLedgerDecimalQuery(factory, guard));
        var opts = Options.Create(new ReconciliationOptions { RoundingTolerance = 0.01m, MaterialityThreshold = materiality });
        return new ReconciliationController(engine, _audit, _registry, opts, hub, NullLogger<ReconciliationController>.Instance)
        {
            ControllerContext = new Microsoft.AspNetCore.Mvc.ControllerContext
            {
                HttpContext = new Microsoft.AspNetCore.Http.DefaultHttpContext()
            }
        };
    }

    [Fact]
    public async Task TieOut_ValidRunTies()
    {
        var ledger = WriteCsv("ledger.csv", "reference,amount\nR1,600.00\nR2,400.00\n");
        var bank = WriteCsv("bank.csv", "reference,amount\nR1,600.00\nR2,400.00\n");
        var l = _registry.Register(ledger, "ledger");
        var b = _registry.Register(bank, "bank");

        const string runId = "run-tieout-1";
        _audit.Append(new AuditEntry { UserId = "t", RunId = runId, EntryType = "run_started" });

        var hub = new FakeHubContext();
        var result = await Recon(hub).TieOut(new TieOutRequest
        {
            RunId = runId, LedgerFileId = l.Id, BankFileId = b.Id  // wp omitted
        });

        Assert.True(result is OkObjectResult, "tieout failed: " + System.Text.Json.JsonSerializer.Serialize((result as ObjectResult)?.Value));
        var ok = Assert.IsType<OkObjectResult>(result);
        var json = System.Text.Json.JsonSerializer.Serialize(ok.Value);
        Assert.Contains("\"arithmetic_ties_out\":true", json);
        Assert.Contains("\"wp_status\":\"unverified\"", json);
        Assert.Contains(hub.Sent, s => s.Method == SessionHubEvents.TieoutCompleted);
        // run_tie_out audit entry appended + chain still valid
        Assert.True(_audit.VerifyChain());
    }

    [Fact]
    public async Task TieOut_UnknownRun_404()
    {
        var hub = new FakeHubContext();
        var result = await Recon(hub).TieOut(new TieOutRequest { RunId = "nope", LedgerFileId = "x", BankFileId = "y" });
        Assert.IsType<NotFoundObjectResult>(result);
    }

    [Fact]
    public async Task TieOut_UnknownFileIds_400()
    {
        const string runId = "run-tieout-2";
        _audit.Append(new AuditEntry { UserId = "t", RunId = runId, EntryType = "run_started" });
        var hub = new FakeHubContext();
        var result = await Recon(hub).TieOut(new TieOutRequest { RunId = runId, LedgerFileId = "x", BankFileId = "y" });
        Assert.IsType<BadRequestObjectResult>(result);
    }

    public void Dispose()
    {
        _registry.Dispose();
        _jobStore.Dispose();
        _audit.Dispose();
        try { Directory.Delete(_root, true); } catch { /* ignore */ }
    }
}
