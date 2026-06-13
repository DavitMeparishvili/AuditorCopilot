using AuditorCopilot.Infrastructure.Audit;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace AuditorCopilot.Infrastructure.Tests;

public sealed class AuditChainTests : IDisposable
{
    readonly string _dbPath;
    readonly AuditStore _store;

    public AuditChainTests()
    {
        _dbPath = Path.Combine(Path.GetTempPath(), $"audit_test_{Guid.NewGuid():N}.db");
        _store = new AuditStore(
            Options.Create(new AuditOptions { DbPath = _dbPath }),
            NullLogger<AuditStore>.Instance);
    }

    AuditEntry MakeEntry(string type = "run_started") => new()
    {
        UserId = "testuser",
        RunId = Guid.NewGuid().ToString(),
        EntryType = type,
    };

    [Fact]
    public void EmptyStoreVerifies()
    {
        Assert.True(_store.VerifyChain());
    }

    [Fact]
    public void AppendNEntriesChainVerifies()
    {
        for (var i = 0; i < 10; i++)
            _store.Append(MakeEntry());
        Assert.True(_store.VerifyChain());
    }

    [Fact]
    public void CanonicalHashStableAcrossAppends()
    {
        var e1 = _store.Append(MakeEntry());
        var e2 = _store.Append(MakeEntry());
        // Both should have non-zero, 64-char hex hashes
        Assert.Equal(64, e1.Hash.Length);
        Assert.Equal(64, e2.Hash.Length);
        Assert.NotEqual(e1.Hash, e2.Hash);
    }

    [Fact]
    public void TamperedPayloadFailsVerification()
    {
        _store.Append(MakeEntry());
        // Tamper directly via SQLite outside the store's append path
        using var conn = new Microsoft.Data.Sqlite.SqliteConnection($"Data Source={_dbPath};Pooling=False");
        conn.Open();
        // Disable the trigger temporarily by rewriting the row with raw UPDATE
        // (In real app this would break the trigger — but in test we bypass by dropping trigger first)
        using var dropTrigger = conn.CreateCommand();
        dropTrigger.CommandText = "DROP TRIGGER IF EXISTS trg_no_update";
        dropTrigger.ExecuteNonQuery();

        using var tamper = conn.CreateCommand();
        tamper.CommandText = "UPDATE audit_log SET reasoning = 'tampered' WHERE seq = 1";
        tamper.ExecuteNonQuery();

        Assert.False(_store.VerifyChain());
    }

    [Fact]
    public void UpdateBlockedByTrigger()
    {
        _store.Append(MakeEntry());
        using var conn = new Microsoft.Data.Sqlite.SqliteConnection($"Data Source={_dbPath};Pooling=False");
        conn.Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "UPDATE audit_log SET reasoning = 'bad' WHERE seq = 1";
        Assert.Throws<Microsoft.Data.Sqlite.SqliteException>(() => cmd.ExecuteNonQuery());
    }

    [Fact]
    public void DeleteBlockedByTrigger()
    {
        _store.Append(MakeEntry());
        using var conn = new Microsoft.Data.Sqlite.SqliteConnection($"Data Source={_dbPath};Pooling=False");
        conn.Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "DELETE FROM audit_log WHERE seq = 1";
        Assert.Throws<Microsoft.Data.Sqlite.SqliteException>(() => cmd.ExecuteNonQuery());
    }

    [Fact]
    public void AppendReturnsSeq()
    {
        var e1 = _store.Append(MakeEntry());
        var e2 = _store.Append(MakeEntry());
        Assert.Equal(1, e1.Seq);
        Assert.Equal(2, e2.Seq);
    }

    public void Dispose()
    {
        _store.Dispose();
        if (File.Exists(_dbPath)) File.Delete(_dbPath);
    }
}
