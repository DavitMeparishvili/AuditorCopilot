using Microsoft.Data.Sqlite;

namespace AuditorCopilot.Infrastructure.Rag;

/// <summary>
/// Separate migration track for an index DB file (D54): the index DBs carry their OWN
/// <c>index_schema_migrations</c> table, independent of audit.db's <c>schema_migrations</c>. v1 creates
/// <c>document_files</c>/<c>document_chunks</c> plus the FTS5 keyword index and the child-vector table.
///
/// The shipped v1 stores child vectors in a plain table scanned with managed cosine (the sanctioned
/// brute-force fallback, §9) so the index works without the native <c>sqlite-vec</c> <c>vec0</c>
/// extension; swapping in <c>vec0</c> is an ADR-004 decision that does not change this interface.
/// </summary>
public static class IndexDbMigrator
{
    static readonly (int Version, string Sql)[] Migrations =
    [
        (1, """
            CREATE TABLE IF NOT EXISTS document_files (
              file_id      TEXT PRIMARY KEY,
              file_path    TEXT NOT NULL,
              file_name    TEXT NOT NULL,
              content_hash TEXT NOT NULL,
              page_count   INTEGER,
              language     TEXT,
              tier         TEXT NOT NULL,
              embed_model  TEXT NOT NULL,
              chunk_count  INTEGER NOT NULL,
              indexed_at   TEXT NOT NULL
            );

            CREATE TABLE IF NOT EXISTS document_chunks (
              chunk_id    TEXT PRIMARY KEY,
              file_id     TEXT NOT NULL,
              parent_id   TEXT,
              level       TEXT NOT NULL,
              ordinal     INTEGER NOT NULL,
              page_start  INTEGER,
              page_end    INTEGER,
              bbox_json   TEXT,
              heading     TEXT,
              text        TEXT NOT NULL,
              token_count INTEGER NOT NULL
            );
            CREATE INDEX IF NOT EXISTS ix_chunks_file   ON document_chunks(file_id);
            CREATE INDEX IF NOT EXISTS ix_chunks_parent ON document_chunks(parent_id);

            -- Child vectors (managed cosine fallback). 384-dim float32 packed as a BLOB.
            CREATE TABLE IF NOT EXISTS vec_chunks (
              chunk_id  TEXT PRIMARY KEY,
              file_id   TEXT NOT NULL,
              embedding BLOB NOT NULL
            );

            -- Keyword index over children (catches exact tokens: clause numbers, amounts, entities).
            CREATE VIRTUAL TABLE IF NOT EXISTS fts_chunks USING fts5(chunk_id UNINDEXED, text, tokenize='unicode61');
            """),
    ];

    public static void Apply(SqliteConnection conn)
    {
        using (var cmd = conn.CreateCommand())
        {
            cmd.CommandText =
                "CREATE TABLE IF NOT EXISTS index_schema_migrations (version INTEGER PRIMARY KEY, applied_at TEXT NOT NULL);";
            cmd.ExecuteNonQuery();
        }

        var applied = new HashSet<int>();
        using (var cmd = conn.CreateCommand())
        {
            cmd.CommandText = "SELECT version FROM index_schema_migrations";
            using var r = cmd.ExecuteReader();
            while (r.Read()) applied.Add(r.GetInt32(0));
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
                cmd.CommandText = "INSERT INTO index_schema_migrations (version, applied_at) VALUES (@v, @t)";
                cmd.Parameters.AddWithValue("@v", version);
                cmd.Parameters.AddWithValue("@t", DateTime.UtcNow.ToString("o"));
                cmd.ExecuteNonQuery();
            }
            tx.Commit();
        }
    }
}
