using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace AuditorCopilot.Infrastructure.Audit;

/// <summary>Phase 6 (§4.5): a read-only audit row for the hub's chronological viewer. Phase 5 fields are
/// nullable so the viewer tolerates pre-Phase-5 rows.</summary>
public sealed record AuditLogRow(
    long Seq, string TsUtc, string RunId, string EntryType,
    string? ProposalId, string? Action, string? Status, string? OldValue, string? NewValue,
    string? ModelUsed, string? SkillIds, string? SkillHash, string? RunMode);

public sealed class AuditStore : IDisposable
{
    readonly SqliteConnection _conn;
    readonly ILogger<AuditStore> _logger;
    readonly object _lock = new();

    public AuditStore(IOptions<AuditOptions> options, ILogger<AuditStore> logger)
    {
        _logger = logger;
        _conn = AuditDbPath.OpenConnection(options.Value.DbPath);
        Initialize();
    }

    void Initialize()
    {
        using var cmd = _conn.CreateCommand();
        cmd.CommandText = """
            CREATE TABLE IF NOT EXISTS audit_log (
              seq                INTEGER PRIMARY KEY AUTOINCREMENT,
              ts_utc             TEXT NOT NULL,
              user_id            TEXT NOT NULL,
              run_id             TEXT NOT NULL,
              entry_type         TEXT NOT NULL,
              proposal_id        TEXT,
              action             TEXT,
              target_json        TEXT,
              old_value          TEXT,
              new_value          TEXT,
              reasoning          TEXT,
              citations_json     TEXT,
              sql_executed       TEXT,
              model_used         TEXT,
              system_prompt_hash TEXT,
              tool_calls_json    TEXT,
              status             TEXT,
              prompt_tokens      INTEGER,
              completion_tokens  INTEGER,
              est_cost_usd       TEXT,
              skill_ids          TEXT,
              skill_hash         TEXT,
              run_mode           TEXT,
              prev_hash          TEXT NOT NULL,
              hash               TEXT NOT NULL
            );

            CREATE TRIGGER IF NOT EXISTS trg_no_update
              BEFORE UPDATE ON audit_log
              BEGIN SELECT RAISE(ABORT, 'audit_log is append-only: UPDATE denied'); END;

            CREATE TRIGGER IF NOT EXISTS trg_no_delete
              BEFORE DELETE ON audit_log
              BEGIN SELECT RAISE(ABORT, 'audit_log is append-only: DELETE denied'); END;
            """;
        cmd.ExecuteNonQuery();
    }

    public AuditEntry Append(AuditEntry entry)
    {
        lock (_lock)
        {
            var prevHash = GetLastHash();
            entry.TsUtc = DateTime.UtcNow.ToString("o");
            entry.PrevHash = prevHash;
            entry.Hash = ComputeHash(prevHash, entry);

            using var cmd = _conn.CreateCommand();
            cmd.CommandText = """
                INSERT INTO audit_log
                  (ts_utc, user_id, run_id, entry_type, proposal_id, action, target_json,
                   old_value, new_value, reasoning, citations_json, sql_executed, model_used,
                   system_prompt_hash, tool_calls_json, status, prompt_tokens, completion_tokens,
                   est_cost_usd, skill_ids, skill_hash, run_mode, prev_hash, hash)
                VALUES
                  (@ts, @uid, @rid, @et, @pid, @act, @tj,
                   @ov, @nv, @re, @cj, @sql, @mod,
                   @sph, @tcj, @st, @pt, @ct,
                   @ec, @sids, @shash, @rmode, @ph, @h)
                RETURNING seq;
                """;

            AddParam(cmd, "@ts", entry.TsUtc);
            AddParam(cmd, "@uid", entry.UserId);
            AddParam(cmd, "@rid", entry.RunId);
            AddParam(cmd, "@et", entry.EntryType);
            AddParam(cmd, "@pid", (object?)entry.ProposalId ?? DBNull.Value);
            AddParam(cmd, "@act", (object?)entry.Action ?? DBNull.Value);
            AddParam(cmd, "@tj", (object?)entry.TargetJson ?? DBNull.Value);
            AddParam(cmd, "@ov", (object?)entry.OldValue ?? DBNull.Value);
            AddParam(cmd, "@nv", (object?)entry.NewValue ?? DBNull.Value);
            AddParam(cmd, "@re", (object?)entry.Reasoning ?? DBNull.Value);
            AddParam(cmd, "@cj", (object?)entry.CitationsJson ?? DBNull.Value);
            AddParam(cmd, "@sql", (object?)entry.SqlExecuted ?? DBNull.Value);
            AddParam(cmd, "@mod", (object?)entry.ModelUsed ?? DBNull.Value);
            AddParam(cmd, "@sph", (object?)entry.SystemPromptHash ?? DBNull.Value);
            AddParam(cmd, "@tcj", (object?)entry.ToolCallsJson ?? DBNull.Value);
            AddParam(cmd, "@st", (object?)entry.Status ?? DBNull.Value);
            AddParam(cmd, "@pt", (object?)entry.PromptTokens ?? (object)DBNull.Value);
            AddParam(cmd, "@ct", (object?)entry.CompletionTokens ?? (object)DBNull.Value);
            AddParam(cmd, "@ec", (object?)entry.EstCostUsd ?? DBNull.Value);
            AddParam(cmd, "@sids", (object?)entry.SkillIds ?? DBNull.Value);
            AddParam(cmd, "@shash", (object?)entry.SkillHash ?? DBNull.Value);
            AddParam(cmd, "@rmode", (object?)entry.RunMode ?? DBNull.Value);
            AddParam(cmd, "@ph", entry.PrevHash);
            AddParam(cmd, "@h", entry.Hash);

            entry.Seq = (long)cmd.ExecuteScalar()!;
            return entry;
        }
    }

    /// <summary>True if any audit entry exists for this run (e.g. run_started). Used by tie-out.</summary>
    public bool RunExists(string runId)
    {
        lock (_lock)
        {
            using var cmd = _conn.CreateCommand();
            cmd.CommandText = "SELECT 1 FROM audit_log WHERE run_id=@rid LIMIT 1";
            cmd.Parameters.AddWithValue("@rid", runId);
            return cmd.ExecuteScalar() is not null;
        }
    }

    /// <summary>
    /// Reads (old_value, new_value) for every approved proposal in a run (§4.7, D28): joins
    /// the 'decision' rows with status='approved' to their originating 'proposal_emitted' row
    /// for the old value, using the written value as the new value.
    /// </summary>
    public IReadOnlyList<Core.Reconciliation.ApprovedProposalSummary> ReadApprovedProposals(string runId)
    {
        lock (_lock)
        {
            // old value comes from proposal_emitted; new value is the written value at decision time.
            var emittedOld = new Dictionary<string, string>(StringComparer.Ordinal);
            using (var cmd = _conn.CreateCommand())
            {
                cmd.CommandText =
                    "SELECT proposal_id, old_value FROM audit_log WHERE run_id=@rid AND entry_type='proposal_emitted'";
                cmd.Parameters.AddWithValue("@rid", runId);
                using var r = cmd.ExecuteReader();
                while (r.Read())
                {
                    if (!r.IsDBNull(0))
                        emittedOld[r.GetString(0)] = r.IsDBNull(1) ? "" : r.GetString(1);
                }
            }

            var result = new List<Core.Reconciliation.ApprovedProposalSummary>();
            using (var cmd = _conn.CreateCommand())
            {
                cmd.CommandText =
                    "SELECT proposal_id, new_value FROM audit_log WHERE run_id=@rid AND entry_type='decision' AND status='approved' ORDER BY seq";
                cmd.Parameters.AddWithValue("@rid", runId);
                using var r = cmd.ExecuteReader();
                while (r.Read())
                {
                    var pid = r.IsDBNull(0) ? "" : r.GetString(0);
                    var newValue = r.IsDBNull(1) ? "" : r.GetString(1);
                    var oldValue = emittedOld.GetValueOrDefault(pid, "0");
                    result.Add(new Core.Reconciliation.ApprovedProposalSummary(oldValue, newValue));
                }
            }
            return result;
        }
    }

    public bool VerifyChain()
    {
        lock (_lock)
        {
            using var cmd = _conn.CreateCommand();
            cmd.CommandText = "SELECT * FROM audit_log ORDER BY seq";
            using var reader = cmd.ExecuteReader();

            string expectedPrevHash = new string('0', 64);
            while (reader.Read())
            {
                var entry = ReadEntry(reader);
                if (entry.PrevHash != expectedPrevHash)
                {
                    _logger.LogError("Chain broken at seq={Seq}: prev_hash mismatch", entry.Seq);
                    return false;
                }
                var recomputed = ComputeHash(entry.PrevHash, entry);
                if (recomputed != entry.Hash)
                {
                    _logger.LogError("Chain broken at seq={Seq}: hash mismatch", entry.Seq);
                    return false;
                }
                expectedPrevHash = entry.Hash;
            }
            return true;
        }
    }

    string GetLastHash()
    {
        using var cmd = _conn.CreateCommand();
        cmd.CommandText = "SELECT hash FROM audit_log ORDER BY seq DESC LIMIT 1";
        var result = cmd.ExecuteScalar();
        return result as string ?? new string('0', 64);
    }

    static string ComputeHash(string prevHash, AuditEntry entry)
    {
        var payload = new SortedDictionary<string, object?>(StringComparer.Ordinal)
        {
            ["prev_hash"] = prevHash,
            ["ts_utc"] = entry.TsUtc,
            ["user_id"] = entry.UserId,
            ["run_id"] = entry.RunId,
            ["entry_type"] = entry.EntryType,
            ["proposal_id"] = entry.ProposalId,
            ["action"] = entry.Action,
            ["target_json"] = entry.TargetJson,
            ["old_value"] = entry.OldValue,
            ["new_value"] = entry.NewValue,
            ["reasoning"] = entry.Reasoning,
            ["status"] = entry.Status,
        };

        // Phase 5 (D66, §4.4): append skill_hash + run_mode ONLY when non-null. Pre-Phase-5 rows
        // (both null) serialize byte-identically to before, so VerifyChain() stays green across the
        // v4 upgrade. skill_ids is stored but NOT hashed (it is implied by skill_hash).
        if (entry.SkillHash is not null) payload["skill_hash"] = entry.SkillHash;
        if (entry.RunMode is not null) payload["run_mode"] = entry.RunMode;

        // D11: UTF-8, keys sorted ordinal, no whitespace
        var json = JsonSerializer.Serialize(payload, new JsonSerializerOptions
        {
            WriteIndented = false,
            PropertyNamingPolicy = null
        });

        var bytes = SHA256.HashData(Encoding.UTF8.GetBytes(json));
        return Convert.ToHexString(bytes).ToLowerInvariant();
    }

    static AuditEntry ReadEntry(SqliteDataReader r) => new()
    {
        Seq = r.GetInt64(r.GetOrdinal("seq")),
        TsUtc = r.GetString(r.GetOrdinal("ts_utc")),
        UserId = r.GetString(r.GetOrdinal("user_id")),
        RunId = r.GetString(r.GetOrdinal("run_id")),
        EntryType = r.GetString(r.GetOrdinal("entry_type")),
        ProposalId = r.IsDBNull(r.GetOrdinal("proposal_id")) ? null : r.GetString(r.GetOrdinal("proposal_id")),
        Action = r.IsDBNull(r.GetOrdinal("action")) ? null : r.GetString(r.GetOrdinal("action")),
        TargetJson = r.IsDBNull(r.GetOrdinal("target_json")) ? null : r.GetString(r.GetOrdinal("target_json")),
        OldValue = r.IsDBNull(r.GetOrdinal("old_value")) ? null : r.GetString(r.GetOrdinal("old_value")),
        NewValue = r.IsDBNull(r.GetOrdinal("new_value")) ? null : r.GetString(r.GetOrdinal("new_value")),
        Reasoning = r.IsDBNull(r.GetOrdinal("reasoning")) ? null : r.GetString(r.GetOrdinal("reasoning")),
        Status = r.IsDBNull(r.GetOrdinal("status")) ? null : r.GetString(r.GetOrdinal("status")),
        SkillIds = HasColumn(r, "skill_ids") && !r.IsDBNull(r.GetOrdinal("skill_ids")) ? r.GetString(r.GetOrdinal("skill_ids")) : null,
        SkillHash = HasColumn(r, "skill_hash") && !r.IsDBNull(r.GetOrdinal("skill_hash")) ? r.GetString(r.GetOrdinal("skill_hash")) : null,
        RunMode = HasColumn(r, "run_mode") && !r.IsDBNull(r.GetOrdinal("run_mode")) ? r.GetString(r.GetOrdinal("run_mode")) : null,
        PrevHash = r.GetString(r.GetOrdinal("prev_hash")),
        Hash = r.GetString(r.GetOrdinal("hash")),
    };

    /// <summary>
    /// Phase 6 (§4.5): a read-only chronological projection for the hub's audit-log viewer. Newest-first,
    /// capped. Carries the Phase 5 fields (<c>model_used</c>/<c>skill_ids</c>/<c>skill_hash</c>/
    /// <c>run_mode</c>) which may be null on pre-Phase-5 rows — the viewer tolerates their absence. This is
    /// a projection of the existing chain; it does not alter the schema or the hash.
    /// </summary>
    public IReadOnlyList<AuditLogRow> ReadRecent(int limit)
    {
        lock (_lock)
        {
            using var cmd = _conn.CreateCommand();
            cmd.CommandText = "SELECT * FROM audit_log ORDER BY seq DESC LIMIT @lim";
            cmd.Parameters.AddWithValue("@lim", Math.Clamp(limit, 1, 1000));
            using var r = cmd.ExecuteReader();
            var list = new List<AuditLogRow>();
            while (r.Read())
            {
                list.Add(new AuditLogRow(
                    r.GetInt64(r.GetOrdinal("seq")),
                    NullStr(r, "ts_utc") ?? "",
                    NullStr(r, "run_id") ?? "",
                    NullStr(r, "entry_type") ?? "",
                    NullStr(r, "proposal_id"),
                    NullStr(r, "action"),
                    NullStr(r, "status"),
                    NullStr(r, "old_value"),
                    NullStr(r, "new_value"),
                    NullStr(r, "model_used"),
                    NullStr(r, "skill_ids"),
                    NullStr(r, "skill_hash"),
                    NullStr(r, "run_mode")));
            }
            return list;
        }
    }

    static string? NullStr(SqliteDataReader r, string col)
    {
        if (!HasColumn(r, col)) return null;
        var i = r.GetOrdinal(col);
        return r.IsDBNull(i) ? null : r.GetString(i);
    }

    static bool HasColumn(SqliteDataReader r, string name)
    {
        for (var i = 0; i < r.FieldCount; i++)
            if (string.Equals(r.GetName(i), name, StringComparison.OrdinalIgnoreCase))
                return true;
        return false;
    }

    static void AddParam(SqliteCommand cmd, string name, object? value) =>
        cmd.Parameters.AddWithValue(name, value);

    public void Dispose() => _conn.Dispose();
}
