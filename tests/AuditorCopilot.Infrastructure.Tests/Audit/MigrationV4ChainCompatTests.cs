using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using AuditorCopilot.Infrastructure.Audit;
using AuditorCopilot.Infrastructure.Files;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace AuditorCopilot.Infrastructure.Tests.Audit;

/// <summary>
/// Phase 5 (D66, §4.4): a pre-built v3 audit.db (no skill columns) must still VerifyChain() after the v4
/// migration; new skill-bearing rows verify; tampering a hashed field (skill_hash / run_mode) breaks the
/// chain; skill_ids is stored-not-hashed (tampering it does NOT break the chain).
/// </summary>
public sealed class MigrationV4ChainCompatTests : IDisposable
{
    readonly string _dbPath;
    readonly string _conn;

    public MigrationV4ChainCompatTests()
    {
        _dbPath = Path.Combine(Path.GetTempPath(), $"audit_v4_{Guid.NewGuid():N}.db");
        _conn = $"Data Source={_dbPath};Pooling=False";
    }

    // Builds a genuine v3-shaped audit_log (no skill columns) with N run_started rows hashed exactly as
    // AuditStore did pre-Phase-5, and marks migrations 1–3 applied.
    void BuildV3Db(int rows)
    {
        using var c = new SqliteConnection(_conn);
        c.Open();
        using (var cmd = c.CreateCommand())
        {
            cmd.CommandText = """
                CREATE TABLE audit_log (
                  seq INTEGER PRIMARY KEY AUTOINCREMENT, ts_utc TEXT NOT NULL, user_id TEXT NOT NULL,
                  run_id TEXT NOT NULL, entry_type TEXT NOT NULL, proposal_id TEXT, action TEXT,
                  target_json TEXT, old_value TEXT, new_value TEXT, reasoning TEXT, citations_json TEXT,
                  sql_executed TEXT, model_used TEXT, system_prompt_hash TEXT, tool_calls_json TEXT,
                  status TEXT, prompt_tokens INTEGER, completion_tokens INTEGER, est_cost_usd TEXT,
                  prev_hash TEXT NOT NULL, hash TEXT NOT NULL);
                CREATE TRIGGER trg_no_update BEFORE UPDATE ON audit_log
                  BEGIN SELECT RAISE(ABORT, 'append-only'); END;
                CREATE TRIGGER trg_no_delete BEFORE DELETE ON audit_log
                  BEGIN SELECT RAISE(ABORT, 'append-only'); END;
                CREATE TABLE schema_migrations (version INTEGER PRIMARY KEY, applied_at TEXT NOT NULL);
                INSERT INTO schema_migrations VALUES (1,'t'),(2,'t'),(3,'t');
                """;
            cmd.ExecuteNonQuery();
        }

        var prev = new string('0', 64);
        for (var i = 0; i < rows; i++)
        {
            var ts = DateTime.UtcNow.AddSeconds(i).ToString("o");
            var runId = $"run-{i}";
            var hash = V3Hash(prev, ts, "tester", runId, "run_started");
            using var cmd = c.CreateCommand();
            cmd.CommandText = """
                INSERT INTO audit_log (ts_utc, user_id, run_id, entry_type, prev_hash, hash)
                VALUES (@ts, 'tester', @rid, 'run_started', @ph, @h);
                """;
            cmd.Parameters.AddWithValue("@ts", ts);
            cmd.Parameters.AddWithValue("@rid", runId);
            cmd.Parameters.AddWithValue("@ph", prev);
            cmd.Parameters.AddWithValue("@h", hash);
            cmd.ExecuteNonQuery();
            prev = hash;
        }
    }

    // Mirrors AuditStore.ComputeHash for a null-skill row (the fixed-subset payload, ordinal-sorted keys).
    static string V3Hash(string prevHash, string ts, string user, string run, string type)
    {
        var payload = new SortedDictionary<string, object?>(StringComparer.Ordinal)
        {
            ["prev_hash"] = prevHash, ["ts_utc"] = ts, ["user_id"] = user, ["run_id"] = run,
            ["entry_type"] = type, ["proposal_id"] = null, ["action"] = null, ["target_json"] = null,
            ["old_value"] = null, ["new_value"] = null, ["reasoning"] = null, ["status"] = null,
        };
        var json = JsonSerializer.Serialize(payload, new JsonSerializerOptions { WriteIndented = false, PropertyNamingPolicy = null });
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(json))).ToLowerInvariant();
    }

    AuditStore OpenStore() =>
        new(Options.Create(new AuditOptions { DbPath = _dbPath }), NullLogger<AuditStore>.Instance);

    void ApplyV4() =>
        new MigrationRunner(Options.Create(new AuditOptions { DbPath = _dbPath }), NullLogger<MigrationRunner>.Instance).Apply();

    [Fact]
    public void PreV4Db_StillVerifies_AfterUpgrade()
    {
        BuildV3Db(5);
        ApplyV4();
        using var store = OpenStore();
        Assert.True(store.VerifyChain());
    }

    [Fact]
    public void NewSkillBearingRows_Verify()
    {
        BuildV3Db(3);
        ApplyV4();
        using var store = OpenStore();
        store.Append(new AuditEntry
        {
            UserId = "tester", RunId = "p5", EntryType = "run_started",
            RunMode = "chat", SkillHash = "abc123", SkillIds = "[\"global:lease-workpaper\"]",
        });
        Assert.True(store.VerifyChain());
    }

    [Fact]
    public void TamperedSkillHash_BreaksChain()
    {
        BuildV3Db(2);
        ApplyV4();
        long seq;
        using (var store = OpenStore())
            seq = store.Append(new AuditEntry { UserId = "t", RunId = "p5", EntryType = "run_started", SkillHash = "good", RunMode = "agent" }).Seq;

        RawUpdate($"UPDATE audit_log SET skill_hash='tampered' WHERE seq={seq}");

        using var verify = OpenStore();
        Assert.False(verify.VerifyChain());
    }

    [Fact]
    public void TamperedRunMode_BreaksChain()
    {
        BuildV3Db(2);
        ApplyV4();
        long seq;
        using (var store = OpenStore())
            seq = store.Append(new AuditEntry { UserId = "t", RunId = "p5", EntryType = "run_started", SkillHash = "h", RunMode = "agent" }).Seq;

        RawUpdate($"UPDATE audit_log SET run_mode='chat' WHERE seq={seq}");

        using var verify = OpenStore();
        Assert.False(verify.VerifyChain());
    }

    [Fact]
    public void TamperedSkillIds_DoesNotBreakChain_StoredNotHashed()
    {
        BuildV3Db(2);
        ApplyV4();
        long seq;
        using (var store = OpenStore())
            seq = store.Append(new AuditEntry { UserId = "t", RunId = "p5", EntryType = "run_started", SkillHash = "h", RunMode = "agent", SkillIds = "[\"a\"]" }).Seq;

        RawUpdate($"UPDATE audit_log SET skill_ids='[\"tampered\"]' WHERE seq={seq}");

        using var verify = OpenStore();
        Assert.True(verify.VerifyChain()); // skill_ids is stored but not hashed
    }

    void RawUpdate(string sql)
    {
        using var c = new SqliteConnection(_conn);
        c.Open();
        using (var drop = c.CreateCommand())
        {
            drop.CommandText = "DROP TRIGGER IF EXISTS trg_no_update";
            drop.ExecuteNonQuery();
        }
        using var cmd = c.CreateCommand();
        cmd.CommandText = sql;
        cmd.ExecuteNonQuery();
    }

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        if (File.Exists(_dbPath)) File.Delete(_dbPath);
    }
}
