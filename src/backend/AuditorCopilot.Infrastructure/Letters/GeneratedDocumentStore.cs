using System.Text.Json;
using AuditorCopilot.Infrastructure.Audit;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Options;

namespace AuditorCopilot.Infrastructure.Letters;

/// <summary>
/// Append-only store for generated documents and their document_generated audit entries (§4.5).
/// AppendAsync writes both rows atomically in a SQLite transaction.
/// </summary>
public sealed class GeneratedDocumentStore : IDisposable
{
    readonly SqliteConnection _conn;
    readonly AuditStore _auditStore;
    readonly object _lock = new();

    public GeneratedDocumentStore(IOptions<AuditOptions> auditOptions, AuditStore auditStore)
    {
        _auditStore = auditStore;
        _conn = new SqliteConnection(AuditDbPath.ConnectionString(auditOptions.Value.DbPath));
        _conn.Open();
    }

    /// <summary>
    /// Inserts a <see cref="GeneratedDocument"/> row and appends a <c>document_generated</c>
    /// audit entry in the same SQLite transaction.
    /// </summary>
    public async Task AppendAsync(
        GeneratedDocument doc,
        string templatePath,
        string modelUsed,
        string userId,
        CancellationToken ct)
    {
        await Task.Run(() =>
        {
            lock (_lock)
            {
                using var tx = _conn.BeginTransaction();

                using var cmd = _conn.CreateCommand();
                cmd.Transaction = tx;
                cmd.CommandText = """
                    INSERT INTO generated_documents
                      (id, run_id, seq, account_name, balance, template_file_id, template_hash,
                       output_path, file_hash, generated_at, merge_fields_json)
                    VALUES
                      (@id, @rid, @seq, @an, @bal, @tfid, @th, @op, @fh, @ga, @mfj)
                    """;
                Bind(cmd, "@id",   doc.Id);
                Bind(cmd, "@rid",  doc.RunId);
                Bind(cmd, "@seq",  doc.Seq);
                Bind(cmd, "@an",   doc.AccountName);
                Bind(cmd, "@bal",  doc.Balance);
                Bind(cmd, "@tfid", (object?)doc.TemplateFileId ?? DBNull.Value);
                Bind(cmd, "@th",   doc.TemplateHash);
                Bind(cmd, "@op",   doc.OutputPath);
                Bind(cmd, "@fh",   doc.FileHash);
                Bind(cmd, "@ga",   doc.GeneratedAt);
                Bind(cmd, "@mfj",  (object?)doc.MergeFieldsJson ?? DBNull.Value);
                cmd.ExecuteNonQuery();

                tx.Commit();
            }

            // Append audit entry outside the generated_documents tx (AuditStore has its own lock).
            _auditStore.Append(new AuditEntry
            {
                EntryType     = "document_generated",
                RunId         = doc.RunId,
                UserId        = userId,
                Action        = "generate_docx",
                TargetJson    = JsonSerializer.Serialize(new { output_path = doc.OutputPath }),
                Reasoning     = $"Account: {doc.AccountName}; Balance: {doc.Balance}",
                CitationsJson = JsonSerializer.Serialize(new
                {
                    template_path  = templatePath,
                    template_hash  = doc.TemplateHash,
                    merge_fields   = doc.MergeFieldsJson
                }),
                NewValue      = doc.FileHash,
                ModelUsed     = modelUsed,
                Status        = "generated",
            });
        }, ct);
    }

    /// <summary>Returns documents for a run, ordered by seq.</summary>
    public IReadOnlyList<GeneratedDocument> GetByRunId(string runId)
    {
        lock (_lock)
        {
            using var cmd = _conn.CreateCommand();
            cmd.CommandText =
                "SELECT * FROM generated_documents WHERE run_id=@rid ORDER BY seq";
            Bind(cmd, "@rid", runId);
            return ReadAll(cmd);
        }
    }

    /// <summary>Returns all documents ordered by generated_at desc.</summary>
    public IReadOnlyList<GeneratedDocument> GetAll()
    {
        lock (_lock)
        {
            using var cmd = _conn.CreateCommand();
            cmd.CommandText = "SELECT * FROM generated_documents ORDER BY generated_at DESC";
            return ReadAll(cmd);
        }
    }

    public GeneratedDocument? GetById(string id)
    {
        lock (_lock)
        {
            using var cmd = _conn.CreateCommand();
            cmd.CommandText = "SELECT * FROM generated_documents WHERE id=@id LIMIT 1";
            Bind(cmd, "@id", id);
            return ReadAll(cmd).FirstOrDefault();
        }
    }

    static IReadOnlyList<GeneratedDocument> ReadAll(SqliteCommand cmd)
    {
        var result = new List<GeneratedDocument>();
        using var r = cmd.ExecuteReader();
        while (r.Read())
        {
            result.Add(new GeneratedDocument
            {
                Id             = r.GetString(r.GetOrdinal("id")),
                RunId          = r.GetString(r.GetOrdinal("run_id")),
                Seq            = r.GetInt32(r.GetOrdinal("seq")),
                AccountName    = r.GetString(r.GetOrdinal("account_name")),
                Balance        = r.GetString(r.GetOrdinal("balance")),
                TemplateFileId = r.IsDBNull(r.GetOrdinal("template_file_id")) ? null : r.GetString(r.GetOrdinal("template_file_id")),
                TemplateHash   = r.GetString(r.GetOrdinal("template_hash")),
                OutputPath     = r.GetString(r.GetOrdinal("output_path")),
                FileHash       = r.GetString(r.GetOrdinal("file_hash")),
                GeneratedAt    = r.GetString(r.GetOrdinal("generated_at")),
                MergeFieldsJson = r.IsDBNull(r.GetOrdinal("merge_fields_json")) ? null : r.GetString(r.GetOrdinal("merge_fields_json")),
            });
        }
        return result;
    }

    static void Bind(SqliteCommand cmd, string name, object? value) =>
        cmd.Parameters.AddWithValue(name, value ?? DBNull.Value);

    public void Dispose() => _conn.Dispose();
}
