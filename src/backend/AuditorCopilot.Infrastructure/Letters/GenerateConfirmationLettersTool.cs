using System.Text.Json;
using System.Text.Json.Nodes;
using AuditorCopilot.Core.Agent;
using AuditorCopilot.Core.LetterGeneration;
using AuditorCopilot.Core.Models;
using AuditorCopilot.Infrastructure.DuckDb;
using AuditorCopilot.Infrastructure.Files;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace AuditorCopilot.Infrastructure.Letters;

/// <summary>
/// Terminal tool that generates one confirmation letter .docx per account entry (§4.3, D37).
/// Calling this ends the agent run with <see cref="RunStatus.DocumentsGenerated"/>.
/// Validation errors are returned as a VALIDATION result JSON for the R4 re-prompt rail.
/// </summary>
public sealed class GenerateConfirmationLettersTool : IToolHandler
{
    readonly DocumentGenerator _generator;
    readonly SourceFileRegistry _registry;
    readonly SqlGuard _sqlGuard;
    readonly LettersOptions _options;
    readonly ILogger<GenerateConfirmationLettersTool> _logger;
    // Stateless; used to re-scan the live template so validation matches what Generate enforces.
    readonly TemplateEngine _templateEngine = new();

    // Set per-run by AuditController before the agent loop starts.
    public string RunId     { get; set; } = "";
    public string UserId    { get; set; } = "";
    public string ModelUsed { get; set; } = "";
    public IProgress<string>? Progress { get; set; }

    public GenerateConfirmationLettersTool(
        DocumentGenerator generator,
        SourceFileRegistry registry,
        SqlGuard sqlGuard,
        IOptions<LettersOptions> lettersOptions,
        ILogger<GenerateConfirmationLettersTool> logger)
    {
        _generator = generator;
        _registry  = registry;
        _sqlGuard  = sqlGuard;
        _options   = lettersOptions.Value;
        _logger    = logger;
    }

    public string ToolName => "generate_confirmation_letters";

    // Flat schema — one level of nesting only, mirroring emit_proposals. Gemini reliably
    // returns MALFORMED_FUNCTION_CALL on open-ended objects (additionalProperties maps) and
    // on objects nested inside array items. Merge fields are therefore passed as a single flat
    // array of scalar-only {letter_index, field_name, field_value} rows, regrouped per-letter
    // server-side in ExecuteAsync.
    public ToolDefinition Definition => new(
        ToolName,
        "Generates one confirmation letter .docx per letter. " +
        "Terminal — calling this ends the run. " +
        "Use only after execute_ledger_query has returned the filtered accounts.",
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
              "description": "ISO date (YYYY-MM-DD) used to populate LetterDate-style fields"
            },
            "fields": {
              "type": "array",
              "description": "Flat list of every merge-field value for every letter. One array entry per (letter, placeholder). Group entries into letters with letter_index: all entries that share a letter_index produce one .docx. Provide every required merge field for every letter.",
              "items": {
                "type": "object",
                "properties": {
                  "letter_index": { "type": "integer", "description": "1-based number identifying the letter this field belongs to. All fields for the same account share one letter_index (1 for the first account, 2 for the second, and so on)." },
                  "field_name":   { "type": "string", "description": "PascalCase placeholder name from the template, e.g. AccountName" },
                  "field_value":  { "type": "string", "description": "Replacement text for this placeholder" }
                },
                "required": ["letter_index", "field_name", "field_value"]
              }
            }
          },
          "required": ["template_file_id", "letter_date", "fields"]
        }
        """);

    /// <summary>
    /// Executes the tool. Returns either a validation-error JSON
    /// (<c>{"validation_errors":[...]}</c>) or a success JSON marked with
    /// <c>"_generation_result":true</c> that AgentRunner uses to exit the loop.
    /// </summary>
    public async Task<string> ExecuteAsync(string argumentsJson, CancellationToken ct)
    {
        // Parse arguments.
        JsonNode? root;
        try { root = JsonNode.Parse(argumentsJson); }
        catch { return ValidationError("Invalid JSON arguments"); }

        var templateFileId = root?["template_file_id"]?.GetValue<string>();
        var letterDate     = root?["letter_date"]?.GetValue<string>();
        var fieldsNode     = root?["fields"]?.AsArray();

        var errors = new List<string>();

        // 1. Validate template_file_id.
        string? templatePath = null;
        IReadOnlySet<string> templatePlaceholders = new SortedSet<string>();

        if (string.IsNullOrWhiteSpace(templateFileId))
        {
            errors.Add("template_file_id is required");
        }
        else
        {
            var templateFile = _registry.Get(templateFileId);
            if (templateFile == null)
                errors.Add($"template_file_id '{templateFileId}' not found in source_files");
            else if (!string.Equals(templateFile.Kind, "template", StringComparison.OrdinalIgnoreCase))
                errors.Add($"template_file_id '{templateFileId}' has kind '{templateFile.Kind}', expected 'template'");
            else
            {
                templatePath = templateFile.FilePath;
                // Validate required merge fields against the LIVE template file, not the registry's
                // stored schema. The registry can be stale (file changed since registration), and
                // TemplateEngine.Generate re-scans the live file — so reading it here keeps tool
                // validation consistent with generation. A divergence then surfaces as a clean
                // re-prompt (naming the missing fields) instead of an all-skip failure at generate time.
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

        // 2. Validate letter_date.
        if (string.IsNullOrWhiteSpace(letterDate))
            errors.Add("letter_date is required");
        else if (!DateOnly.TryParseExact(letterDate, "yyyy-MM-dd", out _))
            errors.Add($"letter_date '{letterDate}' is not a valid ISO date (YYYY-MM-DD)");

        // 3. Validate fields non-empty.
        if (fieldsNode == null || fieldsNode.Count == 0)
        {
            errors.Add("fields must be a non-empty array");
            return ValidationError(string.Join("; ", errors));
        }

        // 4. Regroup the flat field rows into one merge-field map per letter_index.
        // The schema is flat (one nesting level) for Gemini compatibility; the per-letter
        // structure is reconstructed here from the letter_index grouping key.
        var grouped = new SortedDictionary<int, Dictionary<string, string>>();
        for (var i = 0; i < fieldsNode.Count; i++)
        {
            var entry = fieldsNode[i];
            if (entry is null)
            {
                errors.Add($"fields[{i}] is null");
                continue;
            }

            if (!TryReadInt(entry["letter_index"], out var letterIndex))
            {
                errors.Add($"fields[{i}].letter_index is missing or not an integer");
                continue;
            }

            var fieldName = entry["field_name"]?.GetValue<string>();
            if (string.IsNullOrWhiteSpace(fieldName))
            {
                errors.Add($"fields[{i}].field_name is missing");
                continue;
            }

            var fieldValue = entry["field_value"]?.GetValue<string>() ?? "";

            if (!grouped.TryGetValue(letterIndex, out var map))
                grouped[letterIndex] = map = new Dictionary<string, string>(StringComparer.Ordinal);
            map[fieldName] = fieldValue;
        }

        if (errors.Count > 0)
            return ValidationError(string.Join("; ", errors));

        // 5. Validate letter count against the per-run cap.
        if (grouped.Count == 0)
        {
            errors.Add("fields must describe at least one letter");
            return ValidationError(string.Join("; ", errors));
        }
        if (grouped.Count > _options.MaxAccountsPerRun)
            errors.Add($"letter count {grouped.Count} exceeds Letters:MaxAccountsPerRun ({_options.MaxAccountsPerRun})");

        if (errors.Count > 0)
            return ValidationError(string.Join("; ", errors));

        // 6. Validate each letter has every required merge field, then build the accounts.
        var accounts = new List<LetterAccount>();
        foreach (var (letterIndex, mergeFields) in grouped)
        {
            var missingFields = templatePlaceholders.Except(mergeFields.Keys).OrderBy(k => k).ToList();
            if (missingFields.Count > 0)
                errors.Add($"letter {letterIndex} missing required merge fields: {string.Join(", ", missingFields)}");
            else
                accounts.Add(new LetterAccount { MergeFields = mergeFields });
        }

        if (errors.Count > 0)
            return ValidationError(string.Join("; ", errors));

        // 7. Resolve output folder (inside engagement root via SqlGuard).
        string outputFolder;
        if (!string.IsNullOrWhiteSpace(_options.OutputFolder))
        {
            outputFolder = _sqlGuard.CanonicalizeUnderRoot(_options.OutputFolder);
        }
        else
        {
            var defaultFolder = Path.Combine(
                _sqlGuard.Root.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar),
                "letters", "output");
            outputFolder = Path.GetFullPath(defaultFolder);
        }

        // 8. Generate documents.
        var progress = Progress ?? new Progress<string>();
        var result = await _generator.GenerateAllAsync(
            templatePath!,
            templateFileId,
            accounts,
            outputFolder,
            RunId,
            UserId,
            ModelUsed,
            progress,
            ct);

        // Return generation result JSON with sentinel so AgentRunner knows this is a terminal success.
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

    // Reads letter_index leniently: accepts a JSON number or a numeric string (models
    // occasionally quote integers).
    private static bool TryReadInt(JsonNode? node, out int value)
    {
        value = 0;
        if (node is null) return false;
        try
        {
            switch (node.GetValueKind())
            {
                case JsonValueKind.Number:
                    value = node.GetValue<int>();
                    return true;
                case JsonValueKind.String:
                    return int.TryParse(node.GetValue<string>(), out value);
                default:
                    return false;
            }
        }
        catch
        {
            return false;
        }
    }

    private static string ValidationError(string message) =>
        JsonSerializer.Serialize(new { validation_errors = new[] { message } });
}
