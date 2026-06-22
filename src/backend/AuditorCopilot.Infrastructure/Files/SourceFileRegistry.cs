using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using AuditorCopilot.Core.LetterGeneration;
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
    bool IsStale)
{
    /// <summary>
    /// Populated for template files. Null for data files.
    /// Back-compat: legacy templates (flat schema_json) have all-Unbound bindings.
    /// </summary>
    public TemplateBindingSet? Bindings { get; init; }
}

/// <summary>
/// Source-document registry backed by the <c>source_files</c> table in the audit DB (§4.1, D21).
/// CRUD + content-hash staleness. Path canonicalization reuses <see cref="SqlGuard"/>.
/// Phase 3.5: <see cref="GetBindings"/> / <see cref="SetBindings"/> store field bindings in
/// <c>schema_json</c> v2 format (D41).
/// </summary>
public sealed class SourceFileRegistry : IDisposable
{
    static readonly string[] ValidKinds = ["ledger", "bank", "invoice", "template", "other"];

    readonly SqliteConnection _conn;
    readonly SqlGuard _guard;
    readonly SchemaInspector _inspector;
    readonly TemplateEngine _templateEngine = new();
    readonly FilesOptions _options;
    readonly AuditStore _auditStore;
    readonly ILogger<SourceFileRegistry> _logger;
    readonly object _lock = new();

    public SourceFileRegistry(
        IOptions<AuditOptions> auditOptions,
        SqlGuard guard,
        SchemaInspector inspector,
        IOptions<FilesOptions> filesOptions,
        AuditStore auditStore,
        ILogger<SourceFileRegistry> logger)
    {
        _guard = guard;
        _inspector = inspector;
        _options = filesOptions.Value;
        _auditStore = auditStore;
        _logger = logger;
        _conn = new SqliteConnection(AuditDbPath.ConnectionString(auditOptions.Value.DbPath));
        _conn.Open();
    }

    public SourceFileRecord Register(string filePath, string kind)
    {
        kind = string.IsNullOrWhiteSpace(kind) ? "other" : kind.Trim().ToLowerInvariant();
        if (!ValidKinds.Contains(kind))
            throw new ArgumentException($"Invalid kind '{kind}'. Expected one of: {string.Join(", ", ValidKinds)}");

        var canonical = _guard.CanonicalizeUnderRoot(filePath);
        if (!File.Exists(canonical))
            throw new FileNotFoundException("File not found.", canonical);

        var hash = FileHasher.HashFile(canonical);
        IReadOnlyList<SchemaColumn> columns;
        long? rowCount;
        string schemaJson;

        if (string.Equals(kind, "template", StringComparison.OrdinalIgnoreCase))
        {
            var placeholders = _templateEngine.GetPlaceholders(canonical);
            if (placeholders.Count == 0)
                _logger.LogWarning("Template {Path} contains no {{FieldName}} placeholders — confirm the file is correct.", canonical);

            columns = placeholders.OrderBy(n => n).Select(n => new SchemaColumn(n, "placeholder")).ToList();
            rowCount = null;
            schemaJson = BuildTemplateSchema(placeholders, existingSchemaJson: null);
        }
        else
        {
            var (cols, rc) = _inspector.Inspect(canonical);
            columns = cols;
            rowCount = rc;
            schemaJson = JsonSerializer.Serialize(columns);
        }

        var now = DateTime.UtcNow.ToString("o");

        lock (_lock)
        {
            var existingId = FindIdByPath(canonical);
            if (existingId is null)
            {
                EnforceCapacity();
                // For templates, try to preserve existing bindings on first register by reading
                // any pre-existing schema. (For initial inserts there are none, so this is a no-op.)
                if (string.Equals(kind, "template", StringComparison.OrdinalIgnoreCase))
                {
                    var placeholders = _templateEngine.GetPlaceholders(canonical);
                    schemaJson = BuildTemplateSchema(placeholders, null);
                }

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

                var bindings = string.Equals(kind, "template", StringComparison.OrdinalIgnoreCase)
                    ? TemplateBindingSet.Parse(schemaJson) : null;
                return new SourceFileRecord(id, _guard.Root, canonical, Path.GetFileName(canonical),
                    hash, columns, kind, rowCount, now, now, false) { Bindings = bindings };
            }
            else
            {
                // Re-registration: for templates, preserve existing bindings for still-present fields.
                if (string.Equals(kind, "template", StringComparison.OrdinalIgnoreCase))
                {
                    var placeholders = _templateEngine.GetPlaceholders(canonical);
                    var existingSchemaJson = GetSchemaJson(existingId);
                    schemaJson = BuildTemplateSchema(placeholders, existingSchemaJson);
                    columns = placeholders.OrderBy(n => n).Select(n => new SchemaColumn(n, "placeholder")).ToList();
                }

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
                var bindings = string.Equals(kind, "template", StringComparison.OrdinalIgnoreCase)
                    ? TemplateBindingSet.Parse(schemaJson) : null;
                return new SourceFileRecord(existingId, _guard.Root, canonical, Path.GetFileName(canonical),
                    hash, columns, kind, rowCount, added, now, false) { Bindings = bindings };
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
                var kind = r.GetString(r.GetOrdinal("kind"));
                bool stale;
                try { stale = !File.Exists(path) || !string.Equals(FileHasher.HashFile(path), storedHash, StringComparison.Ordinal); }
                catch { stale = true; }

                var schemaJson = r.IsDBNull(r.GetOrdinal("schema_json")) ? "[]" : r.GetString(r.GetOrdinal("schema_json"));

                IReadOnlyList<SchemaColumn> columns;
                TemplateBindingSet? bindings = null;

                if (string.Equals(kind, "template", StringComparison.OrdinalIgnoreCase))
                {
                    // Parse bindings (handles both v2 and legacy array).
                    bindings = TemplateBindingSet.Parse(schemaJson);
                    // schemaColumns for templates must reflect the LIVE placeholder list from the
                    // .docx file, not the stored binding set. The binding set can be a subset of
                    // the live placeholders (partial saves), which would hide unconfigured fields
                    // from the panel and from the tool's completeness check.
                    try
                    {
                        columns = File.Exists(path)
                            ? _templateEngine.GetPlaceholders(path)
                                .OrderBy(n => n, StringComparer.Ordinal)
                                .Select(n => new SchemaColumn(n, "placeholder"))
                                .ToList()
                            : bindings.Fields.Select(f => new SchemaColumn(f.Name, "placeholder")).ToList();
                    }
                    catch
                    {
                        columns = bindings.Fields.Select(f => new SchemaColumn(f.Name, "placeholder")).ToList();
                    }
                }
                else
                {
                    columns = JsonSerializer.Deserialize<List<SchemaColumn>>(schemaJson) ?? [];
                }

                var rcOrd = r.GetOrdinal("row_count");
                result.Add(new SourceFileRecord(
                    r.GetString(r.GetOrdinal("id")),
                    r.GetString(r.GetOrdinal("engagement_root")),
                    path,
                    r.GetString(r.GetOrdinal("file_name")),
                    storedHash,
                    columns,
                    kind,
                    r.IsDBNull(rcOrd) ? null : r.GetInt64(rcOrd),
                    r.GetString(r.GetOrdinal("added_at")),
                    r.GetString(r.GetOrdinal("last_seen")),
                    stale)
                { Bindings = bindings });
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

    // ── Bindings API (T-353) ──────────────────────────────────────────────────────

    /// <summary>
    /// Returns the <see cref="TemplateBindingSet"/> for the given file id.
    /// Returns null if the file is not found or is not a template.
    /// Legacy templates (flat schema_json) return an all-Unbound set.
    /// </summary>
    public TemplateBindingSet? GetBindings(string id)
    {
        lock (_lock)
        {
            var schemaJson = GetSchemaJson(id);
            if (schemaJson is null) return null;

            // Confirm it is a template.
            using var cmd = _conn.CreateCommand();
            cmd.CommandText = "SELECT kind FROM source_files WHERE id=@id";
            Bind(cmd, "@id", id);
            var kind = cmd.ExecuteScalar() as string;
            if (!string.Equals(kind, "template", StringComparison.OrdinalIgnoreCase))
                return null;

            return TemplateBindingSet.Parse(schemaJson);
        }
    }

    /// <summary>
    /// Replaces the bindings for a template file.
    /// Validates every field name against the live template placeholders.
    /// Appends a <c>template_bindings_changed</c> audit entry (D47).
    /// </summary>
    /// <exception cref="KeyNotFoundException">File id not found.</exception>
    /// <exception cref="InvalidOperationException">File is not a template.</exception>
    /// <exception cref="ArgumentException">A binding field name is not a placeholder in the live template.</exception>
    public void SetBindings(string id, TemplateBindingSet bindings, string userId = "system")
    {
        lock (_lock)
        {
            // 1. Validate the target is a known template.
            // Scope the reader to a nested block so its SHARED lock is released before the
            // cross-connection _auditStore.Append write, which needs an EXCLUSIVE lock.
            string kind, filePath;
            {
                using var kindCmd = _conn.CreateCommand();
                kindCmd.CommandText = "SELECT kind, file_path FROM source_files WHERE id=@id";
                Bind(kindCmd, "@id", id);
                using var kr = kindCmd.ExecuteReader();
                if (!kr.Read())
                    throw new KeyNotFoundException($"File '{id}' not found in source_files");
                kind = kr.GetString(0);
                filePath = kr.GetString(1);
            }
            if (!string.Equals(kind, "template", StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException($"File '{id}' has kind '{kind}', not 'template'");

            // 2. Validate all binding names are live placeholders.
            var livePlaceholders = _templateEngine.GetPlaceholders(filePath);
            var invalid = bindings.Fields
                .Select(f => f.Name)
                .Where(n => !livePlaceholders.Contains(n))
                .OrderBy(n => n)
                .ToList();
            if (invalid.Count > 0)
                throw new ArgumentException(
                    $"Binding fields not present in live template: {string.Join(", ", invalid)}");

            // 3. Compute before/after hashes for audit trail.
            var beforeJson = GetSchemaJson(id) ?? "[]";
            var beforeHash = HashJson(beforeJson);
            var newSchemaJson = bindings.Serialize();
            var afterHash = HashJson(newSchemaJson);

            // 4. Persist.
            using var upd = _conn.CreateCommand();
            upd.CommandText = "UPDATE source_files SET schema_json=@schema WHERE id=@id";
            Bind(upd, "@schema", newSchemaJson);
            Bind(upd, "@id", id);
            upd.ExecuteNonQuery();

            // 5. Audit entry (D47).
            _auditStore.Append(new AuditEntry
            {
                UserId = userId,
                RunId = "system",
                EntryType = "template_bindings_changed",
                Action = "update_bindings",
                TargetJson = JsonSerializer.Serialize(new { file_id = id }),
                OldValue = beforeHash,
                NewValue = afterHash,
                Status = "changed",
            });
        }
    }

    // ── Private helpers ───────────────────────────────────────────────────────────

    static string BuildTemplateSchema(IReadOnlySet<string> placeholders, string? existingSchemaJson)
    {
        TemplateBindingSet? existing = existingSchemaJson is not null
            ? TemplateBindingSet.Parse(existingSchemaJson)
            : null;

        // For each placeholder: keep existing binding if present, otherwise create Unbound.
        var fields = placeholders
            .OrderBy(n => n, StringComparer.Ordinal)
            .Select(name =>
            {
                var eb = existing?.Fields.FirstOrDefault(f =>
                    string.Equals(f.Name, name, StringComparison.Ordinal));
                return eb ?? new TemplateBinding(name, BindingSource.Unbound);
            })
            .ToList();

        return new TemplateBindingSet(fields, existing?.DataSource).Serialize();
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

    string? GetSchemaJson(string id)
    {
        using var cmd = _conn.CreateCommand();
        cmd.CommandText = "SELECT schema_json FROM source_files WHERE id=@id";
        Bind(cmd, "@id", id);
        return cmd.ExecuteScalar() as string;
    }

    static string HashJson(string json)
    {
        var bytes = SHA256.HashData(Encoding.UTF8.GetBytes(json));
        return Convert.ToHexString(bytes).ToLowerInvariant();
    }

    static void Bind(SqliteCommand cmd, string name, object? value) =>
        cmd.Parameters.AddWithValue(name, value ?? DBNull.Value);

    public void Dispose() => _conn.Dispose();
}
