using System.Text.Json;
using System.Text.Json.Nodes;
using AuditorCopilot.Core.Agent;
using AuditorCopilot.Core.LetterGeneration;
using AuditorCopilot.Core.Models;
using AuditorCopilot.Core.Reconciliation;
using AuditorCopilot.Infrastructure.DuckDb;
using AuditorCopilot.Infrastructure.Files;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace AuditorCopilot.Infrastructure.Letters;

/// <summary>
/// Terminal tool that generates one confirmation letter .docx per account entry (§4.3, D37).
/// Calling this ends the agent run with <see cref="RunStatus.DocumentsGenerated"/>.
///
/// Phase 3.5: when the template has configured bindings the <see cref="MergeFieldResolver"/>
/// fills all fields deterministically; the LLM never maps columns to placeholders (D42).
/// For templates with no bindings the legacy <c>fields[]</c> flat-array path is used.
/// </summary>
public sealed class GenerateConfirmationLettersTool : IToolHandler
{
    readonly DocumentGenerator _generator;
    readonly SourceFileRegistry _registry;
    readonly SqlGuard _sqlGuard;
    readonly LettersOptions _options;
    readonly ReconciliationOptions? _reconciliationOptions;
    readonly DuckDbConnectionFactory? _duckFactory;
    readonly ILogger<GenerateConfirmationLettersTool> _logger;
    readonly TemplateEngine _templateEngine = new();
    readonly MergeFieldResolver _resolver = new();

    // Set per-run by AuditController before the agent loop starts.
    public string RunId     { get; set; } = "";
    public string UserId    { get; set; } = "";
    public string ModelUsed { get; set; } = "";
    public IProgress<string>? Progress { get; set; }

    /// <summary>
    /// Override row data for testing the binding path without a live data-source binding.
    /// When non-null, the resolver uses these rows instead of a D48 query.
    /// </summary>
    public IReadOnlyList<IReadOnlyDictionary<string, string>>? OverrideRows { get; set; }

    public GenerateConfirmationLettersTool(
        DocumentGenerator generator,
        SourceFileRegistry registry,
        SqlGuard sqlGuard,
        IOptions<LettersOptions> lettersOptions,
        ILogger<GenerateConfirmationLettersTool> logger,
        IOptions<ReconciliationOptions>? reconciliationOptions = null,
        DuckDbConnectionFactory? duckFactory = null)
    {
        _generator = generator;
        _registry  = registry;
        _sqlGuard  = sqlGuard;
        _options   = lettersOptions.Value;
        _logger    = logger;
        _reconciliationOptions = reconciliationOptions?.Value;
        _duckFactory = duckFactory;
    }

    public string ToolName => "generate_confirmation_letters";

    // Combined schema: supports both the binding path (ask_answers) and the legacy path (fields[]).
    // Flat — one level of nesting only; Gemini reliably fails on open-ended objects and objects
    // nested inside array items (MALFORMED_FUNCTION_CALL).
    public ToolDefinition Definition => new(
        ToolName,
        "Generates one confirmation letter .docx per account. " +
        "Terminal — calling this ends the run. " +
        "When bindings are configured use only template_file_id and ask_answers. " +
        "When no bindings are configured supply letter_date and fields[] as in Phase 3.",
        """
        {
          "type": "object",
          "properties": {
            "template_file_id": {
              "type": "string",
              "description": "id from source_files where kind=template"
            },
            "letter_date": {
              "type": "string",
              "description": "ISO date (YYYY-MM-DD); required when no bindings are configured on the template"
            },
            "ask_answers": {
              "type": "array",
              "description": "Answers to ask-type binding fields returned by the server in a previous needs_input response. One entry per ask field.",
              "items": {
                "type": "object",
                "properties": {
                  "name":  { "type": "string", "description": "Placeholder name, e.g. ConfirmationReplyEmail" },
                  "value": { "type": "string", "description": "The answer value" }
                },
                "required": ["name", "value"]
              }
            },
            "fields": {
              "type": "array",
              "description": "Legacy only — flat merge-field values when no bindings are configured on the template. One entry per (letter, placeholder).",
              "items": {
                "type": "object",
                "properties": {
                  "letter_index": { "type": "integer", "description": "1-based letter number" },
                  "field_name":   { "type": "string",  "description": "PascalCase placeholder name" },
                  "field_value":  { "type": "string",  "description": "Replacement text" }
                },
                "required": ["letter_index", "field_name", "field_value"]
              }
            }
          },
          "required": ["template_file_id"]
        }
        """);

    public async Task<string> ExecuteAsync(string argumentsJson, CancellationToken ct)
    {
        JsonNode? root;
        try { root = JsonNode.Parse(argumentsJson); }
        catch { return ValidationError("Invalid JSON arguments"); }

        var templateFileId = root?["template_file_id"]?.GetValue<string>();
        var errors = new List<string>();

        // 1. Validate template.
        string? templatePath = null;
        IReadOnlySet<string> templatePlaceholders = new SortedSet<string>();
        TemplateBindingSet? bindings = null;

        if (string.IsNullOrWhiteSpace(templateFileId))
        {
            errors.Add("template_file_id is required");
        }
        else
        {
            var templateFile = _registry.Get(templateFileId);
            if (templateFile is null)
                errors.Add($"template_file_id '{templateFileId}' not found in source_files");
            else if (!string.Equals(templateFile.Kind, "template", StringComparison.OrdinalIgnoreCase))
                errors.Add($"template_file_id '{templateFileId}' has kind '{templateFile.Kind}', expected 'template'");
            else
            {
                templatePath = templateFile.FilePath;
                bindings = templateFile.Bindings ?? _registry.GetBindings(templateFileId);
                try
                {
                    templatePlaceholders = _templateEngine.GetPlaceholders(templatePath);
                }
                catch (Exception ex)
                {
                    errors.Add($"could not read template '{templateFile.FileName}': {ex.Message}");
                }
            }
        }

        if (errors.Count > 0)
            return ValidationError(string.Join("; ", errors));

        // 2. Choose path: binding-driven or legacy.
        bool useBindings = bindings is not null && bindings.HasAnyBound;

        if (useBindings)
            return await ExecuteBindingPathAsync(root!, templatePath!, templateFileId!, bindings!, templatePlaceholders, ct);
        else
            return await ExecuteLegacyPathAsync(root!, templatePath!, templateFileId!, templatePlaceholders, ct);
    }

    // ── Binding path (Phase 3.5) ──────────────────────────────────────────────────

    async Task<string> ExecuteBindingPathAsync(
        JsonNode args,
        string templatePath,
        string templateFileId,
        TemplateBindingSet bindings,
        IReadOnlySet<string> livePlaceholders,
        CancellationToken ct)
    {
        var errors = new List<string>();

        // Parse ask_answers.
        var askAnswers = new Dictionary<string, string>(StringComparer.Ordinal);
        var answersNode = args["ask_answers"]?.AsArray();
        if (answersNode is not null)
        {
            foreach (var item in answersNode)
            {
                var name  = item?["name"]?.GetValue<string>();
                var value = item?["value"]?.GetValue<string>() ?? "";
                if (!string.IsNullOrWhiteSpace(name))
                    askAnswers[name] = value;
            }
        }

        // Validate all bound field names still match live template (live scan is authoritative).
        var missingInLive = bindings.Fields
            .Where(f => f.Source != BindingSource.Unbound && !livePlaceholders.Contains(f.Name))
            .Select(f => f.Name)
            .OrderBy(n => n)
            .ToList();
        if (missingInLive.Count > 0)
            errors.Add($"binding fields no longer in live template: {string.Join(", ", missingInLive)}");

        // Validate the binding set covers every live placeholder — a partial binding set would
        // pass the resolver but fail at generation when TemplateEngine finds missing merge fields.
        var bindingNames = bindings.Fields.Select(f => f.Name).ToHashSet(StringComparer.Ordinal);
        var notInBindings = livePlaceholders
            .Where(n => !bindingNames.Contains(n))
            .OrderBy(n => n)
            .ToList();
        if (notInBindings.Count > 0)
            errors.Add($"template placeholders not configured in binding set: {string.Join(", ", notInBindings)}. " +
                       "Open Template Parameters and set a source for every field.");

        if (errors.Count > 0)
            return ValidationError(string.Join("; ", errors));

        // Obtain rows.
        var rows = await GetRowsAsync(bindings, ct);
        if (rows is null)
            return ValidationError(
                "template has Column bindings but no data-source binding is configured and no rows were injected; " +
                "set a data-source binding in the Template Parameters panel");

        // Build resolve context.
        var configConstants = BuildConfigConstants();
        var ctx = new ResolveContext(DateOnly.FromDateTime(DateTime.UtcNow), configConstants, askAnswers);

        // Resolve.
        var result = _resolver.Resolve(bindings, rows, ctx);

        if (result.Errors.Count > 0)
            return ValidationError(string.Join("; ", result.Errors));

        if (result.UnresolvedAsks.Count > 0)
        {
            // Return needs_input so the agent asks the user (D44).
            return JsonSerializer.Serialize(new
            {
                needs_input = true,
                ask_fields = result.UnresolvedAsks.ToArray(),
                message = $"I need the following information before generating the letters: {string.Join(", ", result.UnresolvedAsks)}. " +
                          "Please provide the values and I will retry.",
            });
        }

        if (result.Letters.Count == 0)
            return ValidationError("no accounts to generate letters for (empty row set)");

        if (result.Letters.Count > _options.MaxAccountsPerRun)
            return ValidationError(
                $"letter count {result.Letters.Count} exceeds Letters:MaxAccountsPerRun ({_options.MaxAccountsPerRun})");

        // Build LetterAccount list.
        var accounts = result.Letters
            .Select(mergeFields => new LetterAccount { MergeFields = new Dictionary<string, string>(mergeFields) })
            .ToList();

        // Generate.
        return await GenerateAndReturnAsync(templatePath, templateFileId, accounts, ct);
    }

    async Task<IReadOnlyList<IReadOnlyDictionary<string, string>>?> GetRowsAsync(
        TemplateBindingSet bindings,
        CancellationToken ct)
    {
        // Test injection takes precedence.
        if (OverrideRows is not null)
            return OverrideRows;

        // If no column bindings exist, rows are not needed.
        bool needsRows = bindings.Fields.Any(f => f.Source == BindingSource.Column);
        if (!needsRows)
            return Array.Empty<IReadOnlyDictionary<string, string>>();

        // D48: data-source binding.
        if (bindings.DataSource is not null && _duckFactory is not null)
        {
            var dsFile = _registry.Get(bindings.DataSource.FileId);
            if (dsFile is null)
                return null;

            return await RunDataSourceQueryAsync(dsFile.FilePath, bindings.DataSource.Filter, ct);
        }

        return null; // caller will return a validation error
    }

    async Task<IReadOnlyList<IReadOnlyDictionary<string, string>>> RunDataSourceQueryAsync(
        string filePath,
        string? filter,
        CancellationToken ct)
    {
        var escapedPath = filePath.Replace('\\', '/').Replace("'", "''");
        var readFn = Path.GetExtension(filePath).ToLowerInvariant() switch
        {
            ".xlsx"    => "read_xlsx",
            ".parquet" => "read_parquet",
            _          => "read_csv_auto",
        };

        var sql = $"SELECT * FROM {readFn}('{escapedPath}')";

        if (!string.IsNullOrWhiteSpace(filter))
        {
            // Substitute :materiality with the configured threshold (safe: decimal value only).
            var materialityStr = _reconciliationOptions?.MaterialityThreshold.HasValue == true
                ? _reconciliationOptions.MaterialityThreshold.Value.ToString("F2", System.Globalization.CultureInfo.InvariantCulture)
                : "0";
            var substituted = filter.Replace(":materiality", materialityStr,
                StringComparison.OrdinalIgnoreCase);
            sql += $" WHERE {substituted}";
        }

        await Task.Yield(); // ensure async context

        using var conn = _duckFactory!.CreateRunConnection();
        var rows = new List<IReadOnlyDictionary<string, string>>();

        using var cmd = conn.CreateCommand();
        cmd.CommandText = sql;
        ct.ThrowIfCancellationRequested();

        using var reader = cmd.ExecuteReader();
        var colNames = Enumerable.Range(0, reader.FieldCount)
            .Select(i => reader.GetName(i))
            .ToArray();

        while (reader.Read())
        {
            var row = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            for (var i = 0; i < colNames.Length; i++)
                row[colNames[i]] = reader.IsDBNull(i) ? "" : reader.GetValue(i)?.ToString() ?? "";
            rows.Add(row);
        }

        return rows;
    }

    IReadOnlyDictionary<string, string> BuildConfigConstants()
    {
        var d = new Dictionary<string, string>(StringComparer.Ordinal);
        if (_options.AuditFirmName is not null)
            d["Letters:AuditFirmName"] = _options.AuditFirmName;
        if (_options.BalanceAsOfDate is not null)
            d["Letters:BalanceAsOfDate"] = _options.BalanceAsOfDate;
        if (_options.ConfirmationReplyEmail is not null)
            d["Letters:ConfirmationReplyEmail"] = _options.ConfirmationReplyEmail;
        d["Letters:ConfirmationDeadlineDays"] = _options.ConfirmationDeadlineDays.ToString();
        return d;
    }

    // ── Legacy path (Phase 3) ─────────────────────────────────────────────────────

    async Task<string> ExecuteLegacyPathAsync(
        JsonNode args,
        string templatePath,
        string templateFileId,
        IReadOnlySet<string> templatePlaceholders,
        CancellationToken ct)
    {
        var errors = new List<string>();

        var letterDate = args["letter_date"]?.GetValue<string>();
        var fieldsNode = args["fields"]?.AsArray();

        if (string.IsNullOrWhiteSpace(letterDate))
            errors.Add("letter_date is required when no bindings are configured");
        else if (!DateOnly.TryParseExact(letterDate, "yyyy-MM-dd", out _))
            errors.Add($"letter_date '{letterDate}' is not a valid ISO date (YYYY-MM-DD)");

        if (fieldsNode is null || fieldsNode.Count == 0)
        {
            errors.Add("fields must be a non-empty array (or configure bindings on the template)");
            return ValidationError(string.Join("; ", errors));
        }

        var grouped = new SortedDictionary<int, Dictionary<string, string>>();
        for (var i = 0; i < fieldsNode.Count; i++)
        {
            var entry = fieldsNode[i];
            if (entry is null) { errors.Add($"fields[{i}] is null"); continue; }

            if (!TryReadInt(entry["letter_index"], out var letterIndex))
            {
                errors.Add($"fields[{i}].letter_index is missing or not an integer");
                continue;
            }
            var fieldName  = entry["field_name"]?.GetValue<string>();
            if (string.IsNullOrWhiteSpace(fieldName)) { errors.Add($"fields[{i}].field_name is missing"); continue; }
            var fieldValue = entry["field_value"]?.GetValue<string>() ?? "";

            if (!grouped.TryGetValue(letterIndex, out var map))
                grouped[letterIndex] = map = new Dictionary<string, string>(StringComparer.Ordinal);
            map[fieldName] = fieldValue;
        }

        if (errors.Count > 0)
            return ValidationError(string.Join("; ", errors));

        if (grouped.Count == 0)
            return ValidationError("fields must describe at least one letter");

        if (grouped.Count > _options.MaxAccountsPerRun)
            return ValidationError(
                $"letter count {grouped.Count} exceeds Letters:MaxAccountsPerRun ({_options.MaxAccountsPerRun})");

        var accounts = new List<LetterAccount>();
        foreach (var (letterIndex, mergeFields) in grouped)
        {
            var missing = templatePlaceholders.Except(mergeFields.Keys).OrderBy(k => k).ToList();
            if (missing.Count > 0)
                errors.Add($"letter {letterIndex} missing required merge fields: {string.Join(", ", missing)}");
            else
                accounts.Add(new LetterAccount { MergeFields = mergeFields });
        }

        if (errors.Count > 0)
            return ValidationError(string.Join("; ", errors));

        return await GenerateAndReturnAsync(templatePath, templateFileId, accounts, ct);
    }

    // ── Shared generation ─────────────────────────────────────────────────────────

    async Task<string> GenerateAndReturnAsync(
        string templatePath,
        string templateFileId,
        List<LetterAccount> accounts,
        CancellationToken ct)
    {
        string outputFolder;
        if (!string.IsNullOrWhiteSpace(_options.OutputFolder))
            outputFolder = _sqlGuard.CanonicalizeUnderRoot(_options.OutputFolder);
        else
        {
            var defaultFolder = Path.Combine(
                _sqlGuard.Root.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar),
                "letters", "output");
            outputFolder = Path.GetFullPath(defaultFolder);
        }

        var progress = Progress ?? new Progress<string>();
        var result = await _generator.GenerateAllAsync(
            templatePath, templateFileId, accounts, outputFolder,
            RunId, UserId, ModelUsed, progress, ct);

        return JsonSerializer.Serialize(new
        {
            generated_count   = result.GeneratedCount,
            skipped_count     = result.SkippedCount,
            output_folder     = result.OutputFolder,
            documents         = result.Documents.Select(d => new
            {
                doc_id       = d.DocId,
                account_name = d.AccountName,
                balance      = d.Balance,
                output_path  = d.OutputPath,
            }).ToArray(),
            skipped           = result.Skipped.Select(s => new
            {
                account_name = s.AccountName,
                reason       = s.Reason,
            }).ToArray(),
            _generation_result = true,
        });
    }

    // ── Helpers ───────────────────────────────────────────────────────────────────

    static bool TryReadInt(JsonNode? node, out int value)
    {
        value = 0;
        if (node is null) return false;
        try
        {
            return node.GetValueKind() switch
            {
                System.Text.Json.JsonValueKind.Number => (value = node.GetValue<int>(), true).Item2,
                System.Text.Json.JsonValueKind.String => int.TryParse(node.GetValue<string>(), out value),
                _ => false,
            };
        }
        catch { return false; }
    }

    static string ValidationError(string message) =>
        JsonSerializer.Serialize(new { validation_errors = new[] { message } });
}
