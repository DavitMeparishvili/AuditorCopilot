using System.Text.Json;
using AuditorCopilot.Core.Normalization;
using AuditorCopilot.Infrastructure.Audit;
using AuditorCopilot.Infrastructure.DuckDb;
using AuditorCopilot.Infrastructure.Files;
using AuditorCopilot.Infrastructure.Letters;
using AuditorCopilot.Core.LetterGeneration;
using DocumentFormat.OpenXml;
using DocumentFormat.OpenXml.Packaging;
using DocumentFormat.OpenXml.Wordprocessing;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace AuditorCopilot.Infrastructure.Tests.Letters;

/// <summary>
/// Covers the <see cref="GenerateConfirmationLettersTool"/> argument contract — specifically the
/// flat <c>fields[]</c> schema adopted after the open-ended <c>merge_fields</c> object triggered
/// Gemini MALFORMED_FUNCTION_CALL. Exercises the regrouping/validation that AgentRunner relies on.
/// </summary>
public sealed class GenerateConfirmationLettersToolTests : IDisposable
{
    readonly string _root;
    readonly SourceFileRegistry _registry;
    readonly GenerateConfirmationLettersTool _tool;
    readonly GeneratedDocumentStore _store;
    readonly AuditStore _auditStore;
    readonly string _templateFileId;

    static readonly string[] TemplateFields =
        ["AccountName", "AccountRef", "Address", "AuditFirmName", "Balance", "ConfirmationDeadline", "ContactName", "LetterDate"];

    public GenerateConfirmationLettersToolTests()
    {
        _root = Path.Combine(Path.GetTempPath(), "ac_lt_" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(_root);

        var dbPath = Path.Combine(_root, "audit.db");
        var auditOpts = Options.Create(new AuditOptions { DbPath = dbPath });
        new MigrationRunner(auditOpts, NullLogger<MigrationRunner>.Instance).Apply();
        _auditStore = new AuditStore(auditOpts, NullLogger<AuditStore>.Instance);
        _store = new GeneratedDocumentStore(auditOpts, _auditStore);

        var guard = new SqlGuard(_root, 100_000);
        var factory = new DuckDbConnectionFactory(Options.Create(new DuckOptions()), new AccountingFormatNormalizer());
        var inspector = new SchemaInspector(factory, guard);
        _registry = new SourceFileRegistry(auditOpts, guard, inspector,
            Options.Create(new FilesOptions()), _auditStore,
            NullLogger<SourceFileRegistry>.Instance);

        var templatePath = Path.Combine(_root, "template.docx");
        CreateTemplate(templatePath);
        _templateFileId = _registry.Register(templatePath, "template").Id;

        var lettersOpts = Options.Create(new LettersOptions { MaxAccountsPerRun = 200 });
        var generator = new DocumentGenerator(new TemplateEngine(), _store, lettersOpts, NullLogger<DocumentGenerator>.Instance);
        _tool = new GenerateConfirmationLettersTool(
            generator, _registry, guard, lettersOpts, NullLogger<GenerateConfirmationLettersTool>.Instance)
        {
            RunId = "run-1",
            UserId = "u",
            ModelUsed = "m",
        };
    }

    // ─── The schema must stay Gemini-safe (flat, no open-ended objects) ─────────────

    [Fact]
    public void Definition_SchemaIsFlat_NoOpenEndedObjectsOrNesting()
    {
        var schema = _tool.Definition.InputSchemaJson;

        // The original bug: an open-ended object (additionalProperties map) that Gemini
        // cannot fill. It must not reappear anywhere in the schema.
        Assert.DoesNotContain("additionalProperties", schema);

        // Each fields[] item must expose only scalar properties (one nesting level, like emit_proposals).
        var itemProps = JsonDocument.Parse(schema).RootElement
            .GetProperty("properties").GetProperty("fields")
            .GetProperty("items").GetProperty("properties");
        foreach (var prop in itemProps.EnumerateObject())
        {
            var type = prop.Value.GetProperty("type").GetString();
            Assert.True(type is "string" or "integer" or "number" or "boolean",
                $"fields item property '{prop.Name}' has non-scalar type '{type}' — Gemini chokes on nested objects.");
        }
    }

    // ─── Happy path ─────────────────────────────────────────────────────────────────

    [Fact]
    public async Task Execute_FlatFieldsForTwoLetters_GeneratesBoth()
    {
        var args = BuildFields(
            Letter(1, "Acme Corp", "AR-001"),
            Letter(2, "Delta Ltd", "AR-004"));

        var result = await _tool.ExecuteAsync(args, default);
        var root = JsonDocument.Parse(result).RootElement;

        Assert.True(root.GetProperty("_generation_result").GetBoolean());
        Assert.Equal(2, root.GetProperty("generated_count").GetInt32());
        Assert.Equal(0, root.GetProperty("skipped_count").GetInt32());
    }

    [Fact]
    public async Task Execute_LetterIndexAsNumericString_StillGroups()
    {
        // Models occasionally quote integers; the tool reads letter_index leniently.
        var fields = TemplateFields
            .Select(f => new { letter_index = "1", field_name = f, field_value = $"v-{f}" });
        var args = JsonSerializer.Serialize(new
        {
            template_file_id = _templateFileId,
            letter_date = "2026-06-21",
            fields,
        });

        var result = await _tool.ExecuteAsync(args, default);
        Assert.Equal(1, JsonDocument.Parse(result).RootElement.GetProperty("generated_count").GetInt32());
    }

    // ─── Validation (R4 re-prompt rail) ───────────────────────────────────────────────

    [Fact]
    public async Task Execute_MissingMergeField_ReturnsPerLetterValidationError()
    {
        // Letter 1 is complete; letter 2 is missing "Balance".
        var letter1 = Letter(1, "Acme Corp", "AR-001");
        var letter2 = TemplateFields.Where(f => f != "Balance")
            .Select(f => new { letter_index = 2, field_name = f, field_value = $"v-{f}" });

        var args = JsonSerializer.Serialize(new
        {
            template_file_id = _templateFileId,
            letter_date = "2026-06-21",
            fields = letter1.Concat(letter2.Cast<object>()),
        });

        var errors = await ExecuteAndGetValidationErrors(args);
        Assert.Contains(errors, e => e.Contains("letter 2") && e.Contains("Balance"));
    }

    [Fact]
    public async Task Execute_ValidatesAgainstLiveTemplate_NotStaleRegistry()
    {
        // Register with the standard fields, then overwrite the file on disk with an extra
        // placeholder. The tool must validate against the live template (now requiring the extra
        // field), not the stale registry schema — otherwise generation would fail after validation.
        var livePath = _registry.Get(_templateFileId)!.FilePath;
        WriteTemplate(livePath, TemplateFields.Append("ExtraField"));

        // Supply only the originally-registered fields (no ExtraField).
        var args = JsonSerializer.Serialize(new
        {
            template_file_id = _templateFileId,
            letter_date = "2026-06-21",
            fields = Letter(1, "Acme Corp", "AR-001"),
        });

        var errors = await ExecuteAndGetValidationErrors(args);
        Assert.Contains(errors, e => e.Contains("ExtraField"));
    }

    [Fact]
    public async Task Execute_EmptyFields_ReturnsValidationError()
    {
        var args = JsonSerializer.Serialize(new
        {
            template_file_id = _templateFileId,
            letter_date = "2026-06-21",
            fields = Array.Empty<object>(),
        });

        var errors = await ExecuteAndGetValidationErrors(args);
        Assert.Contains(errors, e => e.Contains("fields"));
    }

    [Fact]
    public async Task Execute_InvalidLetterDate_ReturnsValidationError()
    {
        var args = JsonSerializer.Serialize(new
        {
            template_file_id = _templateFileId,
            letter_date = "not-a-date",
            fields = Letter(1, "Acme Corp", "AR-001"),
        });

        var errors = await ExecuteAndGetValidationErrors(args);
        Assert.Contains(errors, e => e.Contains("letter_date"));
    }

    // ─── Binding path (Phase 3.5) ─────────────────────────────────────────────────────

    [Fact]
    public async Task Execute_WithBindings_NoFieldsNeeded_GeneratesLetters()
    {
        // Set full column bindings on the template.
        var bindings = new AuditorCopilot.Core.LetterGeneration.TemplateBindingSet(
            TemplateFields.Select(f => new AuditorCopilot.Core.LetterGeneration.TemplateBinding(
                f,
                AuditorCopilot.Core.LetterGeneration.BindingSource.Column,
                Ref: f.ToLowerInvariant())).ToList());
        _registry.SetBindings(_templateFileId, bindings);

        // Inject rows directly (simulates data-source binding result or agent-supplied rows).
        var rows = new List<IReadOnlyDictionary<string, string>>
        {
            TemplateFields.ToDictionary(f => f.ToLowerInvariant(), f => $"v-{f}") as IReadOnlyDictionary<string, string>,
        };

        // Build the binding-path arguments (no fields[] required).
        var args = System.Text.Json.JsonSerializer.Serialize(new
        {
            template_file_id = _templateFileId,
        });

        // Inject rows via the test escape hatch.
        _tool.OverrideRows = rows;
        var result = await _tool.ExecuteAsync(args, default);
        var root = System.Text.Json.JsonDocument.Parse(result).RootElement;

        Assert.True(root.GetProperty("_generation_result").GetBoolean());
        Assert.Equal(1, root.GetProperty("generated_count").GetInt32());
    }

    [Fact]
    public async Task Execute_WithBindings_UnresolvedAsk_ReturnsNeedsInput()
    {
        var bindings = new AuditorCopilot.Core.LetterGeneration.TemplateBindingSet(
            TemplateFields.Select(f => f == "AuditFirmName"
                ? new AuditorCopilot.Core.LetterGeneration.TemplateBinding(
                    f, AuditorCopilot.Core.LetterGeneration.BindingSource.Ask)
                : new AuditorCopilot.Core.LetterGeneration.TemplateBinding(
                    f, AuditorCopilot.Core.LetterGeneration.BindingSource.Column,
                    Ref: f.ToLowerInvariant())).ToList());
        _registry.SetBindings(_templateFileId, bindings);

        var rows = new List<IReadOnlyDictionary<string, string>>
        {
            TemplateFields.ToDictionary(f => f.ToLowerInvariant(), f => $"v-{f}") as IReadOnlyDictionary<string, string>,
        };
        _tool.OverrideRows = rows;

        var args = System.Text.Json.JsonSerializer.Serialize(new { template_file_id = _templateFileId });
        var result = await _tool.ExecuteAsync(args, default);
        var root = System.Text.Json.JsonDocument.Parse(result).RootElement;

        Assert.True(root.GetProperty("needs_input").GetBoolean());
        var askFields = root.GetProperty("ask_fields").EnumerateArray()
            .Select(e => e.GetString() ?? "").ToList();
        Assert.Contains("AuditFirmName", askFields);
    }

    [Fact]
    public async Task Execute_WithBindings_UnboundField_ReturnsValidationError()
    {
        // Keep one field Unbound — should block generation.
        var bindings = new AuditorCopilot.Core.LetterGeneration.TemplateBindingSet(
            TemplateFields.Select(f => f == "Balance"
                ? new AuditorCopilot.Core.LetterGeneration.TemplateBinding(
                    f, AuditorCopilot.Core.LetterGeneration.BindingSource.Column,
                    Ref: "balance")
                : new AuditorCopilot.Core.LetterGeneration.TemplateBinding(
                    f, AuditorCopilot.Core.LetterGeneration.BindingSource.Unbound)).ToList());
        _registry.SetBindings(_templateFileId, bindings);

        _tool.OverrideRows = [TemplateFields.ToDictionary(f => f.ToLowerInvariant(), f => "v")
            as IReadOnlyDictionary<string, string>];

        var args = System.Text.Json.JsonSerializer.Serialize(new { template_file_id = _templateFileId });
        var errors = await ExecuteAndGetValidationErrors(args);
        Assert.Contains(errors, e => e.Contains("unbound"));
    }

    [Fact]
    public async Task Execute_WithBindings_AskAnswerProvided_GeneratesLetters()
    {
        var bindings = new AuditorCopilot.Core.LetterGeneration.TemplateBindingSet(
            TemplateFields.Select(f => f == "AuditFirmName"
                ? new AuditorCopilot.Core.LetterGeneration.TemplateBinding(
                    f, AuditorCopilot.Core.LetterGeneration.BindingSource.Ask)
                : new AuditorCopilot.Core.LetterGeneration.TemplateBinding(
                    f, AuditorCopilot.Core.LetterGeneration.BindingSource.Column,
                    Ref: f.ToLowerInvariant())).ToList());
        _registry.SetBindings(_templateFileId, bindings);

        _tool.OverrideRows = [TemplateFields.ToDictionary(f => f.ToLowerInvariant(), f => $"v-{f}")
            as IReadOnlyDictionary<string, string>];

        var args = System.Text.Json.JsonSerializer.Serialize(new
        {
            template_file_id = _templateFileId,
            ask_answers = new[] { new { name = "AuditFirmName", value = "Acme Audit LLP" } },
        });
        var result = await _tool.ExecuteAsync(args, default);
        var root = System.Text.Json.JsonDocument.Parse(result).RootElement;

        Assert.True(root.GetProperty("_generation_result").GetBoolean());
        Assert.Equal(1, root.GetProperty("generated_count").GetInt32());
    }

    // ─── Helpers ──────────────────────────────────────────────────────────────────────

    string BuildFields(params IEnumerable<object>[] letters) =>
        JsonSerializer.Serialize(new
        {
            template_file_id = _templateFileId,
            letter_date = "2026-06-21",
            fields = letters.SelectMany(l => l),
        });

    // A complete set of field rows for one letter (every template placeholder present).
    static IEnumerable<object> Letter(int index, string accountName, string accountRef) =>
        TemplateFields.Select(f => (object)new
        {
            letter_index = index,
            field_name = f,
            field_value = f switch
            {
                "AccountName" => accountName,
                "AccountRef" => accountRef,
                _ => $"v-{f}",
            },
        });

    static async Task<List<string>> ExecuteAndGetValidationErrorsCore(GenerateConfirmationLettersTool tool, string args)
    {
        var result = await tool.ExecuteAsync(args, default);
        var root = JsonDocument.Parse(result).RootElement;
        Assert.True(root.TryGetProperty("validation_errors", out var errs),
            $"expected validation_errors, got: {result}");
        return errs.EnumerateArray().Select(e => e.GetString() ?? "").ToList();
    }

    Task<List<string>> ExecuteAndGetValidationErrors(string args) =>
        ExecuteAndGetValidationErrorsCore(_tool, args);

    static void CreateTemplate(string path) => WriteTemplate(path, TemplateFields);

    static void WriteTemplate(string path, IEnumerable<string> fields)
    {
        using var doc = WordprocessingDocument.Create(path, WordprocessingDocumentType.Document);
        var main = doc.AddMainDocumentPart();
        var body = new Body();
        foreach (var f in fields)
            body.AppendChild(new Paragraph(new Run(
                new Text($"{{{{{f}}}}}") { Space = SpaceProcessingModeValues.Preserve })));
        main.Document = new Document(body);
        main.Document.Save();
    }

    public void Dispose()
    {
        _registry.Dispose();
        _store.Dispose();
        _auditStore.Dispose();
        try { Directory.Delete(_root, true); } catch { }
    }
}
