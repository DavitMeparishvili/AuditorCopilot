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

    /// <summary>Phase 4 (§4.1): "engagement" | "global". Non-document kinds are always engagement.</summary>
    public string Tier { get; init; } = "engagement";

    /// <summary>Phase 4: false for an image-only/scanned PDF (registered but not indexable).</summary>
    public bool HasTextLayer { get; init; } = true;

    /// <summary>Phase 4 (§4.1): derived index status for document files
    /// (unindexed | queued | parsing | embedding | ready | failed | not_indexable). Null otherwise.</summary>
    public string? IndexStatus { get; init; }
}

/// <summary>
/// Source-document registry backed by the <c>source_files</c> table in the audit DB (§4.1, D21).
/// CRUD + content-hash staleness. Path canonicalization reuses <see cref="SqlGuard"/>.
/// Phase 3.5: <see cref="GetBindings"/> / <see cref="SetBindings"/> store field bindings in
/// <c>schema_json</c> v2 format (D41).
/// </summary>
public sealed class SourceFileRegistry : IDisposable
{
    static readonly string[] ValidKinds = ["ledger", "bank", "invoice", "template", "document", "other"];
    static readonly string[] ValidTiers = ["engagement", "global"];

    readonly SqliteConnection _conn;
    readonly SqlGuard _guard;
    readonly SchemaInspector _inspector;
    readonly TemplateEngine _templateEngine = new();
    readonly FilesOptions _options;
    readonly AuditStore _auditStore;
    readonly ILogger<SourceFileRegistry> _logger;
    readonly object _lock = new();

    // Phase 4 (§4.1): optional so existing (non-RAG) construction is unchanged. Document registration
    // requires the extractor + job store; global-tier registration requires the RAG options.
    readonly Core.Rag.IPdfExtractor? _pdfExtractor;
    readonly Rag.EmbeddingJobStore? _jobStore;
    readonly Core.Rag.RagOptions? _ragOptions;

    public SourceFileRegistry(
        IOptions<AuditOptions> auditOptions,
        SqlGuard guard,
        SchemaInspector inspector,
        IOptions<FilesOptions> filesOptions,
        AuditStore auditStore,
        ILogger<SourceFileRegistry> logger,
        Core.Rag.IPdfExtractor? pdfExtractor = null,
        Rag.EmbeddingJobStore? jobStore = null,
        IOptions<Core.Rag.RagOptions>? ragOptions = null)
    {
        _guard = guard;
        _inspector = inspector;
        _options = filesOptions.Value;
        _auditStore = auditStore;
        _logger = logger;
        _pdfExtractor = pdfExtractor;
        _jobStore = jobStore;
        _ragOptions = ragOptions?.Value;
        _conn = AuditDbPath.OpenConnection(auditOptions.Value.DbPath);
    }

    public SourceFileRecord Register(string filePath, string kind) => Register(filePath, kind, "engagement");

    public SourceFileRecord Register(string filePath, string kind, string tier)
    {
        kind = string.IsNullOrWhiteSpace(kind) ? "other" : kind.Trim().ToLowerInvariant();
        if (!ValidKinds.Contains(kind))
            throw new ArgumentException($"Invalid kind '{kind}'. Expected one of: {string.Join(", ", ValidKinds)}");

        // Tiering applies only to documents (§4.1); everything else is engagement.
        tier = string.IsNullOrWhiteSpace(tier) ? "engagement" : tier.Trim().ToLowerInvariant();
        if (!string.Equals(kind, "document", StringComparison.Ordinal)) tier = "engagement";
        if (!ValidTiers.Contains(tier))
            throw new ArgumentException($"Invalid tier '{tier}'. Expected one of: {string.Join(", ", ValidTiers)}");

        // Documents canonicalize under the tier's root (engagement root, or Rag:GlobalLibraryRoot, D54).
        string canonical;
        if (string.Equals(tier, "global", StringComparison.Ordinal))
        {
            var globalRoot = _ragOptions?.GlobalLibraryRoot;
            if (string.IsNullOrWhiteSpace(globalRoot))
                throw new ArgumentException("Global-tier registration requires Rag:GlobalLibraryRoot to be configured.");
            canonical = CanonicalizeUnder(globalRoot, filePath);
        }
        else
        {
            canonical = _guard.CanonicalizeUnderRoot(filePath);
        }

        if (!File.Exists(canonical))
            throw new FileNotFoundException("File not found.", canonical);

        // ── Document branch (§4.1): probe metadata via IPdfExtractor, no DuckDB schema. ──
        if (string.Equals(kind, "document", StringComparison.Ordinal))
            return RegisterDocument(canonical, tier);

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

    /// <summary>
    /// Registers a <c>kind=document</c> file (§4.1): probes PDF metadata, stores it in
    /// <c>schema_json</c> (no DuckDB schema), and enqueues a local indexing job when the PDF has an
    /// extractable text layer. An image-only/scanned PDF registers successfully but is marked not
    /// indexable — never a silent empty index (§1.3).
    /// </summary>
    SourceFileRecord RegisterDocument(string canonical, string tier)
    {
        // _pdfExtractor and _jobStore are always registered in DI (cheap, no model), so null
        // checks don't guard against a missing model. Check Enabled instead.
        if (_ragOptions?.Enabled != true)
            throw new InvalidOperationException("Document registration requires RAG to be configured (Rag:EmbeddingModelPath).");

        var root = string.Equals(tier, "global", StringComparison.Ordinal)
            ? Path.GetFullPath(_ragOptions!.GlobalLibraryRoot!) : _guard.Root;
        var hash = FileHasher.HashFile(canonical);
        var probe = _pdfExtractor.Probe(canonical);
        if (!string.Equals(probe.Language, "en", StringComparison.OrdinalIgnoreCase))
            _logger.LogWarning("Document {Path} language detected as '{Lang}'; the embedder is English-only (§1.3).",
                canonical, probe.Language);

        var schemaJson = JsonSerializer.Serialize(new
        {
            pageCount = probe.PageCount,
            language = probe.Language,
            hasTextLayer = probe.HasTextLayer,
        });
        var name = Path.GetFileName(canonical);
        var now = DateTime.UtcNow.ToString("o");
        string id, indexStatus;

        lock (_lock)
        {
            var existingId = FindIdByPath(canonical);
            if (existingId is null)
            {
                EnforceCapacity();
                id = Guid.NewGuid().ToString();
                using var cmd = _conn.CreateCommand();
                cmd.CommandText = """
                    INSERT INTO source_files
                      (id, engagement_root, file_path, file_name, file_hash, schema_json, kind, tier, row_count, added_at, last_seen)
                    VALUES (@id, @root, @path, @name, @hash, @schema, 'document', @tier, NULL, @added, @seen)
                    """;
                Bind(cmd, "@id", id); Bind(cmd, "@root", root); Bind(cmd, "@path", canonical);
                Bind(cmd, "@name", name); Bind(cmd, "@hash", hash); Bind(cmd, "@schema", schemaJson);
                Bind(cmd, "@tier", tier); Bind(cmd, "@added", now); Bind(cmd, "@seen", now);
                cmd.ExecuteNonQuery();
            }
            else
            {
                id = existingId;
                using var cmd = _conn.CreateCommand();
                cmd.CommandText = """
                    UPDATE source_files
                       SET file_hash=@hash, schema_json=@schema, kind='document', tier=@tier, row_count=NULL, last_seen=@seen
                     WHERE id=@id
                    """;
                Bind(cmd, "@hash", hash); Bind(cmd, "@schema", schemaJson); Bind(cmd, "@tier", tier);
                Bind(cmd, "@seen", now); Bind(cmd, "@id", id);
                cmd.ExecuteNonQuery();
            }

            if (probe.HasTextLayer)
            {
                _jobStore.Enqueue(id, tier);
                indexStatus = "queued";
            }
            else
            {
                indexStatus = "not_indexable";
                _logger.LogInformation("Document {Path} has no text layer (scanned/image PDF); not indexable.", canonical);
            }
        }

        var added = GetAddedAt(id) ?? now;
        return new SourceFileRecord(id, root, canonical, name, hash, [], "document", null, added, now, false)
        {
            Tier = tier,
            HasTextLayer = probe.HasTextLayer,
            IndexStatus = indexStatus,
        };
    }

    static string CanonicalizeUnder(string root, string rawPath)
    {
        if (string.IsNullOrWhiteSpace(rawPath)) throw new UnauthorizedAccessException("Empty path");
        if (rawPath.Contains("://", StringComparison.Ordinal))
            throw new UnauthorizedAccessException($"Remote/URI paths are not allowed: {rawPath}");
        var fullRoot = Path.GetFullPath(root);
        var full = Path.IsPathRooted(rawPath) ? Path.GetFullPath(rawPath) : Path.GetFullPath(Path.Combine(fullRoot, rawPath));
        var comparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        if (!full.StartsWith(fullRoot, comparison))
            throw new UnauthorizedAccessException($"Path '{rawPath}' is outside the global library root");
        return full;
    }

    static bool ReadHasTextLayer(string schemaJson)
    {
        try
        {
            var el = JsonDocument.Parse(schemaJson).RootElement;
            return !el.TryGetProperty("hasTextLayer", out var h) || h.ValueKind != JsonValueKind.False;
        }
        catch { return true; }
    }

    /// <summary>Lists registered files with a live staleness check (re-hash; never written back).</summary>
    public IReadOnlyList<SourceFileRecord> List()
    {
        lock (_lock)
        {
            var result = new List<SourceFileRecord>();
            // Latest queue status per document (§4.1 index_status join). Empty when RAG is not wired.
            var latestStatus = _jobStore?.LatestStatusByFile() ?? new Dictionary<string, string>();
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
                else if (string.Equals(kind, "document", StringComparison.OrdinalIgnoreCase))
                {
                    columns = [];   // documents carry no DuckDB schema (§4.1)
                }
                else
                {
                    columns = JsonSerializer.Deserialize<List<SchemaColumn>>(schemaJson) ?? [];
                }

                var id = r.GetString(r.GetOrdinal("id"));
                var tierOrd = r.GetOrdinal("tier");
                var tier = r.IsDBNull(tierOrd) ? "engagement" : r.GetString(tierOrd);

                // Derived index status for documents (§4.1).
                bool hasTextLayer = true;
                string? indexStatus = null;
                if (string.Equals(kind, "document", StringComparison.OrdinalIgnoreCase))
                {
                    hasTextLayer = ReadHasTextLayer(schemaJson);
                    indexStatus = !hasTextLayer ? "not_indexable"
                        : latestStatus.TryGetValue(id, out var s) ? s : "unindexed";
                }

                var rcOrd = r.GetOrdinal("row_count");
                result.Add(new SourceFileRecord(
                    id,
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
                { Bindings = bindings, Tier = tier, HasTextLayer = hasTextLayer, IndexStatus = indexStatus });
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
