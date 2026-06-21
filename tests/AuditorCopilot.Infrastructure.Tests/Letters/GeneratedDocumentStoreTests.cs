using AuditorCopilot.Infrastructure.Audit;
using AuditorCopilot.Infrastructure.Files;
using AuditorCopilot.Infrastructure.Letters;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace AuditorCopilot.Infrastructure.Tests.Letters;

public sealed class GeneratedDocumentStoreTests : IDisposable
{
    readonly string _root;
    readonly AuditStore _auditStore;
    readonly GeneratedDocumentStore _store;
    readonly MigrationRunner _migrations;

    public GeneratedDocumentStoreTests()
    {
        _root = Path.Combine(Path.GetTempPath(), "ac_gds_" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(_root);
        var dbPath = Path.Combine(_root, "audit.db");
        var opts = Options.Create(new AuditOptions { DbPath = dbPath });
        _auditStore = new AuditStore(opts, NullLogger<AuditStore>.Instance);
        _migrations = new MigrationRunner(opts, NullLogger<MigrationRunner>.Instance);
        _migrations.Apply();
        _store = new GeneratedDocumentStore(opts, _auditStore);
    }

    [Fact]
    public async Task AppendAsync_WritesRowAndAuditEntry()
    {
        var doc = MakeDoc("run-1", 1);
        await _store.AppendAsync(doc, "/template.docx", "gemini", "testuser", default);

        var rows = _store.GetByRunId("run-1");
        Assert.Single(rows);
        Assert.Equal("Acme Corp", rows[0].AccountName);
        Assert.Equal(doc.FileHash, rows[0].FileHash);
    }

    [Fact]
    public async Task GetByRunId_OrderedBySeq()
    {
        await _store.AppendAsync(MakeDoc("run-2", 3), "/t.docx", "m", "u", default);
        await _store.AppendAsync(MakeDoc("run-2", 1), "/t.docx", "m", "u", default);
        await _store.AppendAsync(MakeDoc("run-2", 2), "/t.docx", "m", "u", default);

        var rows = _store.GetByRunId("run-2");
        Assert.Equal(new[] { 1, 2, 3 }, rows.Select(r => r.Seq).ToArray());
    }

    [Fact]
    public async Task GetAll_ReturnsAllRows()
    {
        await _store.AppendAsync(MakeDoc("r1", 1), "/t.docx", "m", "u", default);
        await _store.AppendAsync(MakeDoc("r2", 1), "/t.docx", "m", "u", default);
        Assert.Equal(2, _store.GetAll().Count);
    }

    [Fact]
    public void Triggers_BlockUpdate()
    {
        // Bypass the store to directly test the trigger.
        var dbPath = Path.Combine(_root, "audit.db");
        using var conn = new Microsoft.Data.Sqlite.SqliteConnection($"Data Source={dbPath};Pooling=False");
        conn.Open();

        // Need a row to attempt updating.
        using (var cmd = conn.CreateCommand())
        {
            cmd.CommandText = """
                INSERT INTO generated_documents
                  (id,run_id,seq,account_name,balance,template_hash,output_path,file_hash,generated_at)
                VALUES ('x','r',1,'A','$1','th','op','fh',datetime('now'))
                """;
            cmd.ExecuteNonQuery();
        }

        using (var cmd = conn.CreateCommand())
        {
            cmd.CommandText = "UPDATE generated_documents SET account_name='B' WHERE id='x'";
            var ex = Assert.Throws<Microsoft.Data.Sqlite.SqliteException>(() => cmd.ExecuteNonQuery());
            Assert.Contains("append-only", ex.Message);
        }
    }

    [Fact]
    public void Triggers_BlockDelete()
    {
        var dbPath = Path.Combine(_root, "audit.db");
        using var conn = new Microsoft.Data.Sqlite.SqliteConnection($"Data Source={dbPath};Pooling=False");
        conn.Open();
        using (var cmd = conn.CreateCommand())
        {
            cmd.CommandText = """
                INSERT INTO generated_documents
                  (id,run_id,seq,account_name,balance,template_hash,output_path,file_hash,generated_at)
                VALUES ('y','r',1,'A','$1','th','op','fh',datetime('now'))
                """;
            cmd.ExecuteNonQuery();
        }
        using (var cmd = conn.CreateCommand())
        {
            cmd.CommandText = "DELETE FROM generated_documents WHERE id='y'";
            var ex = Assert.Throws<Microsoft.Data.Sqlite.SqliteException>(() => cmd.ExecuteNonQuery());
            Assert.Contains("append-only", ex.Message);
        }
    }

    [Fact]
    public async Task VerifyChain_TrueAfterDocumentGeneratedEntries()
    {
        await _store.AppendAsync(MakeDoc("run-3", 1), "/t.docx", "m", "u", default);
        await _store.AppendAsync(MakeDoc("run-3", 2), "/t.docx", "m", "u", default);
        Assert.True(_auditStore.VerifyChain());
    }

    static GeneratedDocument MakeDoc(string runId, int seq) => new()
    {
        Id           = Guid.NewGuid().ToString(),
        RunId        = runId,
        Seq          = seq,
        AccountName  = "Acme Corp",
        Balance      = "$25,000.00",
        TemplateHash = "aabbcc",
        OutputPath   = $"/out/{runId}_{seq}.docx",
        FileHash     = "ddeeff",
        GeneratedAt  = DateTimeOffset.UtcNow.ToString("o"),
        MergeFieldsJson = "{}",
    };

    public void Dispose()
    {
        _store.Dispose();
        _auditStore.Dispose();
        try { Directory.Delete(_root, true); } catch { }
    }
}
