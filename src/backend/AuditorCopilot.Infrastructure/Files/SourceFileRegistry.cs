using System.Text.Json;
using AuditorCopilot.Infrastructure.Audit;
using AuditorCopilot.Infrastructure.DuckDb;
using AuditorCopilot.Infrastructure.Letters;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace AuditorCopilot.Infrastructure.Files;

public sealed record SourceFileRecord(
    string Id,
    string EngagementRoot,
    string FilePath,
    string FileName,
    string FileHash,
    IReadOnlyList<SchemaColumn> SchemaColumns,
    string Kind,
    long? RowCount,
    string AddedAt,
    string LastSeen,
    bool IsStale);

/// <summary>
/// Source-document registry backed by the <c>source_files</c> table in the audit DB (§4.1, D21).
/// CRUD + content-hash staleness. Path canonicalization reuses <see cref="SqlGuard"/>.
/// </summary>
public sealed class SourceFileRegistry : IDisposable
{
    static readonly string[] ValidKinds = ["ledger", "bank", "invoice", "template", "other"];

    readonly SqliteConnection _conn;
    readonly SqlGuard _guard;
    readonly SchemaInspector _inspector;
    readonly TemplateEngine _templateEngine = new();
    readonly FilesOptions _options;
    readonly ILogger<SourceFileRegistry> _logger;
    readonly object _lock = new();

    public SourceFileRegistry(
        IOptions<AuditOptions> auditOptions,
        SqlGuard guard,
        SchemaInspector inspector,
        IOptions<FilesOptions> filesOptions,
        ILogger<SourceFileRegistry> logger)
    {
        _guard = guard;
        _inspector = inspector;
        _options = filesOptions.Value;
        _logger = logger;
        _conn = new SqliteConnection(AuditDbPath.ConnectionString(auditOptions.Value.DbPath));
        _conn.Open();
    }

    public SourceFileRecord Register(string filePath, string kind)
    {
        kind = string.IsNullOrWhiteSpace(kind) ? "other" : kind.Trim().ToLowerInvariant();
        if (!ValidKinds.Contains(kind))
            throw new ArgumentException($"Invalid kind '{kind}'. Expected one of: {string.Join(", ", ValidKinds)}");

        // 1. Canonicalize + assert under engagement root (throws UnauthorizedAccessException).
        var canonical = _guard.CanonicalizeUnderRoot(filePath);
        if (!File.Exists(canonical))
            throw new FileNotFoundException("File not found.", canonical);

        // 2. Hash. 3. Inspect schema + row count.
        var hash = FileHasher.HashFile(canonical);
        IReadOnlyList<SchemaColumn> columns;
        long? rowCount;
        if (string.Equals(kind, "template", StringComparison.OrdinalIgnoreCase))
        {
            // Templates: scan for {{FieldName}} placeholders instead of DuckDB DESCRIBE.
            var placeholders = _templateEngine.GetPlaceholders(canonical);
            if (placeholders.Count == 0)
                _logger.LogWarning("Template {Path} contains no {{FieldName}} placeholders — confirm the file is correct.", canonical);
            // Store placeholder names as SchemaColumn with DuckDbType="placeholder" for compatibility.
            columns = placeholders.Select(n => new SchemaColumn(n, "placeholder")).ToList();
            rowCount = null;
        }
        else
        {
            var (cols, rc) = _inspector.Inspect(canonical);
            columns = cols;
            rowCount = rc;
        }
        var schemaJson = JsonSerializer.Serialize(columns);
        var now = DateTime.UtcNow.ToString("o");

        lock (_lock)
        {
            var existingId = FindIdByPath(canonical);
            if (existingId is null)
            {
                EnforceCapacity();
                var id = Guid.NewGuid().ToString();
                using var cmd = _conn.CreateCommand();
                cmd.CommandText = """
                    INSERT INTO source_files
                      (id, engagement_root, file_path, file_name, file_hash, schema_json, kind, row_count, added_at, last_seen)
                    VALUES (@id, @root, @path, @name, @hash, @schema, @kind, @rows, @added, @seen)
                    """;
                Bind(cmd, "@id", id);
                Bind(cmd, "@root", _guard.Root);
                Bind(cmd, "@path", canonical);
                Bind(cmd, "@name", Path.GetFileName(canonical));
                Bind(cmd, "@hash", hash);
                Bind(cmd, "@schema", schemaJson);
                Bind(cmd, "@kind", kind);
                Bind(cmd, "@rows", rowCount);
                Bind(cmd, "@added", now);
                Bind(cmd, "@seen", now);
                cmd.ExecuteNonQuery();
                return new SourceFileRecord(id, _guard.Root, canonical, Path.GetFileName(canonical),
                    hash, columns, kind, rowCount, now, now, false);
            }
            else
            {
                // Upsert on file_path conflict: refresh hash, schema, kind, last_seen, row_count.
                using var cmd = _conn.CreateCommand();
                cmd.CommandText = """
                    UPDATE source_files
                       SET file_hash=@hash, schema_json=@schema, kind=@kind, row_count=@rows, last_seen=@seen
                     WHERE id=@id
                    """;
                Bind(cmd, "@hash", hash);
                Bind(cmd, "@schema", schemaJson);
                Bind(cmd, "@kind", kind);
                Bind(cmd, "@rows", rowCount);
                Bind(cmd, "@seen", now);
                Bind(cmd, "@id", existingId);
                cmd.ExecuteNonQuery();
                var added = GetAddedAt(existingId) ?? now;
                return new SourceFileRecord(existingId, _guard.Root, canonical, Path.GetFileName(canonical),
                    hash, columns, kind, rowCount, added, now, false);
            }
        }
    }

    /// <summary>Lists registered files with a live staleness check (re-hash; never written back).</summary>
    public IReadOnlyList<SourceFileRecord> List()
    {
        lock (_lock)
        {
            var result = new List<SourceFileRecord>();
            using var cmd = _conn.CreateCommand();
            cmd.CommandText = "SELECT * FROM source_files ORDER BY added_at";
            using var r = cmd.ExecuteReader();
            while (r.Read())
            {
                var path = r.GetString(r.GetOrdinal("file_path"));
                var storedHash = r.GetString(r.GetOrdinal("file_hash"));
                bool stale;
                try { stale = !File.Exists(path) || !string.Equals(FileHasher.HashFile(path), storedHash, StringComparison.Ordinal); }
                catch { stale = true; }

                var schemaJson = r.IsDBNull(r.GetOrdinal("schema_json")) ? "[]" : r.GetString(r.GetOrdinal("schema_json"));
                var columns = JsonSerializer.Deserialize<List<SchemaColumn>>(schemaJson) ?? [];
                var rcOrd = r.GetOrdinal("row_count");

                result.Add(new SourceFileRecord(
                    r.GetString(r.GetOrdinal("id")),
                    r.GetString(r.GetOrdinal("engagement_root")),
                    path,
                    r.GetString(r.GetOrdinal("file_name")),
                    storedHash,
                    columns,
                    r.GetString(r.GetOrdinal("kind")),
                    r.IsDBNull(rcOrd) ? null : r.GetInt64(rcOrd),
                    r.GetString(r.GetOrdinal("added_at")),
                    r.GetString(r.GetOrdinal("last_seen")),
                    stale));
            }
            return result;
        }
    }

    public SourceFileRecord? Get(string id) => List().FirstOrDefault(f => f.Id == id);

    public bool Remove(string id)
    {
        lock (_lock)
        {
            using var cmd = _conn.CreateCommand();
            cmd.CommandText = "DELETE FROM source_files WHERE id=@id";
            Bind(cmd, "@id", id);
            return cmd.ExecuteNonQuery() > 0;
        }
    }

    void EnforceCapacity()
    {
        using var cmd = _conn.CreateCommand();
        cmd.CommandText = "SELECT COUNT(*) FROM source_files";
        var count = Convert.ToInt32(cmd.ExecuteScalar());
        if (count >= _options.MaxRegisteredFiles)
            throw new InvalidOperationException(
                $"Registered-file limit reached ({_options.MaxRegisteredFiles}). Remove a file before adding another.");
    }

    string? FindIdByPath(string canonicalPath)
    {
        using var cmd = _conn.CreateCommand();
        cmd.CommandText = "SELECT id FROM source_files WHERE file_path=@p";
        Bind(cmd, "@p", canonicalPath);
        return cmd.ExecuteScalar() as string;
    }

    string? GetAddedAt(string id)
    {
        using var cmd = _conn.CreateCommand();
        cmd.CommandText = "SELECT added_at FROM source_files WHERE id=@id";
        Bind(cmd, "@id", id);
        return cmd.ExecuteScalar() as string;
    }

    static void Bind(SqliteCommand cmd, string name, object? value) =>
        cmd.Parameters.AddWithValue(name, value ?? DBNull.Value);

    public void Dispose() => _conn.Dispose();
}
