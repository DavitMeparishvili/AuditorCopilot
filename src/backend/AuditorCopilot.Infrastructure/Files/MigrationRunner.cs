using AuditorCopilot.Infrastructure.Audit;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace AuditorCopilot.Infrastructure.Files;

/// <summary>
/// Versioned schema migrations for the audit DB (T-202, §4.1). Applied on startup after
/// the audit-chain verification. Each migration runs at most once, tracked in
/// <c>schema_migrations</c>; running the whole set a second time is a no-op.
/// </summary>
public sealed class MigrationRunner(IOptions<AuditOptions> options, ILogger<MigrationRunner> logger)
{
    readonly string _connectionString = AuditDbPath.ConnectionString(options.Value.DbPath);

    // (version, DDL). Append new migrations with strictly increasing versions; never edit a
    // shipped migration in place.
    static readonly (int Version, string Sql)[] Migrations =
    [
        (1, """
            CREATE TABLE IF NOT EXISTS source_files (
              id              TEXT PRIMARY KEY,
              engagement_root TEXT NOT NULL,
              file_path       TEXT NOT NULL UNIQUE,
              file_name       TEXT NOT NULL,
              file_hash       TEXT NOT NULL,
              schema_json     TEXT,
              kind            TEXT NOT NULL,
              row_count       INTEGER,
              added_at        TEXT NOT NULL,
              last_seen       TEXT NOT NULL
            );
            """),
        (2, """
            CREATE TABLE IF NOT EXISTS generated_documents (
              id                TEXT PRIMARY KEY,
              run_id            TEXT NOT NULL,
              seq               INTEGER NOT NULL,
              account_name      TEXT NOT NULL,
              balance           TEXT NOT NULL,
              template_file_id  TEXT,
              template_hash     TEXT NOT NULL,
              output_path       TEXT NOT NULL,
              file_hash         TEXT NOT NULL,
              generated_at      TEXT NOT NULL,
              merge_fields_json TEXT
            );

            CREATE TRIGGER IF NOT EXISTS no_update_generated_documents
              BEFORE UPDATE ON generated_documents BEGIN
                SELECT RAISE(ABORT, 'generated_documents is append-only'); END;

            CREATE TRIGGER IF NOT EXISTS no_delete_generated_documents
              BEFORE DELETE ON generated_documents BEGIN
                SELECT RAISE(ABORT, 'generated_documents is append-only'); END;
            """),
    ];

    public void Apply()
    {
        using var conn = new SqliteConnection(_connectionString);
        conn.Open();

        using (var cmd = conn.CreateCommand())
        {
            cmd.CommandText = """
                CREATE TABLE IF NOT EXISTS schema_migrations (
                  version INTEGER PRIMARY KEY,
                  applied_at TEXT NOT NULL
                );
                """;
            cmd.ExecuteNonQuery();
        }

        var applied = new HashSet<int>();
        using (var cmd = conn.CreateCommand())
        {
            cmd.CommandText = "SELECT version FROM schema_migrations";
            using var reader = cmd.ExecuteReader();
            while (reader.Read()) applied.Add(reader.GetInt32(0));
        }

        foreach (var (version, sql) in Migrations.OrderBy(m => m.Version))
        {
            if (applied.Contains(version)) continue;

            using var tx = conn.BeginTransaction();
            using (var cmd = conn.CreateCommand())
            {
                cmd.Transaction = tx;
                cmd.CommandText = sql;
                cmd.ExecuteNonQuery();
            }
            using (var cmd = conn.CreateCommand())
            {
                cmd.Transaction = tx;
                cmd.CommandText = "INSERT INTO schema_migrations (version, applied_at) VALUES (@v, @t)";
                cmd.Parameters.AddWithValue("@v", version);
                cmd.Parameters.AddWithValue("@t", DateTime.UtcNow.ToString("o"));
                cmd.ExecuteNonQuery();
            }
            tx.Commit();
            logger.LogInformation("Applied schema migration v{Version}", version);
        }
    }
}
