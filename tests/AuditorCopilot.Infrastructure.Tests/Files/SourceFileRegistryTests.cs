using AuditorCopilot.Core.Normalization;
using AuditorCopilot.Infrastructure.Audit;
using AuditorCopilot.Infrastructure.DuckDb;
using AuditorCopilot.Infrastructure.Files;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace AuditorCopilot.Infrastructure.Tests.Files;

public sealed class SourceFileRegistryTests : IDisposable
{
    readonly string _root;
    readonly string _dbPath;
    readonly SourceFileRegistry _registry;
    readonly AuditStore _auditStore;
    readonly MigrationRunner _migrations;

    public SourceFileRegistryTests()
    {
        _root = Path.Combine(Path.GetTempPath(), "ac_reg_" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(_root);
        _dbPath = Path.Combine(_root, "audit.db");

        var auditOpts = Options.Create(new AuditOptions { DbPath = _dbPath });
        _migrations = new MigrationRunner(auditOpts, NullLogger<MigrationRunner>.Instance);
        _migrations.Apply();

        _auditStore = new AuditStore(auditOpts, NullLogger<AuditStore>.Instance);

        var guard = new SqlGuard(_root, 100_000);
        var factory = new DuckDbConnectionFactory(Options.Create(new DuckOptions()), new AccountingFormatNormalizer());
        var inspector = new SchemaInspector(factory, guard);
        _registry = new SourceFileRegistry(auditOpts, guard, inspector,
            Options.Create(new FilesOptions()), _auditStore,
            NullLogger<SourceFileRegistry>.Instance);
    }

    string WriteCsv(string name, string content)
    {
        var p = Path.Combine(_root, name);
        File.WriteAllText(p, content);
        return p;
    }

    [Fact]
    public void RegisterInsertsRowWithSchema()
    {
        var path = WriteCsv("ledger.csv", "date,reference,amount\n2024-01-01,R1,100.00\n");
        var rec = _registry.Register(path, "ledger");
        Assert.Equal("ledger", rec.Kind);
        Assert.Contains(rec.SchemaColumns, c => c.Name == "reference");
        Assert.Equal(1, rec.RowCount);
        Assert.False(rec.IsStale);
    }

    [Fact]
    public void ReRegisterUpsertsHash()
    {
        var path = WriteCsv("bank.csv", "reference,amount\nR1,1\n");
        var first = _registry.Register(path, "bank");
        File.WriteAllText(path, "reference,amount\nR1,1\nR2,2\n");
        var second = _registry.Register(path, "bank");
        Assert.Equal(first.Id, second.Id);                 // same row
        Assert.NotEqual(first.FileHash, second.FileHash);  // hash refreshed
        Assert.Single(_registry.List());                   // not duplicated
    }

    [Fact]
    public void ListReportsStalenessAfterModification()
    {
        var path = WriteCsv("ledger.csv", "reference,amount\nR1,1\n");
        _registry.Register(path, "ledger");
        Assert.False(_registry.List().Single().IsStale);

        File.WriteAllText(path, "reference,amount\nR1,999\n");
        Assert.True(_registry.List().Single().IsStale);
    }

    [Fact]
    public void RemoveDeletesRow()
    {
        var path = WriteCsv("ledger.csv", "reference,amount\nR1,1\n");
        var rec = _registry.Register(path, "ledger");
        Assert.True(_registry.Remove(rec.Id));
        Assert.Empty(_registry.List());
        Assert.False(_registry.Remove(rec.Id));   // already gone
    }

    [Fact]
    public void RegisterOutsideRootThrows()
    {
        var outside = Path.Combine(Path.GetTempPath(), "ac_outside_" + Guid.NewGuid().ToString("N")[..6] + ".csv");
        File.WriteAllText(outside, "a\n1\n");
        try
        {
            Assert.Throws<UnauthorizedAccessException>(() => _registry.Register(outside, "ledger"));
        }
        finally { File.Delete(outside); }
    }

    [Fact]
    public void MigrationIsIdempotent()
    {
        _migrations.Apply();   // second apply — no error
        _migrations.Apply();
    }

    public void Dispose()
    {
        _registry.Dispose();
        _auditStore.Dispose();
        try { Directory.Delete(_root, true); } catch { /* ignore */ }
    }
}
