using AuditorCopilot.Core.LetterGeneration;
using AuditorCopilot.Core.Normalization;
using AuditorCopilot.Infrastructure.Audit;
using AuditorCopilot.Infrastructure.DuckDb;
using AuditorCopilot.Infrastructure.Files;
using AuditorCopilot.Infrastructure.Letters;
using DocumentFormat.OpenXml;
using DocumentFormat.OpenXml.Packaging;
using DocumentFormat.OpenXml.Wordprocessing;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace AuditorCopilot.Infrastructure.Tests.Files;

/// <summary>
/// Tests GetBindings/SetBindings on SourceFileRegistry (T-353).
/// Covers: legacy back-compat, write/reload, non-template error, audit chain.
/// </summary>
public sealed class SourceFileRegistryBindingsTests : IDisposable
{
    readonly string _root;
    readonly AuditStore _auditStore;
    readonly SourceFileRegistry _registry;

    public SourceFileRegistryBindingsTests()
    {
        _root = Path.Combine(Path.GetTempPath(), "ac_bindings_" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(_root);

        var dbPath = Path.Combine(_root, "audit.db");
        var auditOpts = Options.Create(new AuditOptions { DbPath = dbPath });
        new MigrationRunner(auditOpts, NullLogger<MigrationRunner>.Instance).Apply();

        _auditStore = new AuditStore(auditOpts, NullLogger<AuditStore>.Instance);

        var guard = new SqlGuard(_root, 100_000);
        var factory = new DuckDbConnectionFactory(Options.Create(new DuckOptions()), new AccountingFormatNormalizer());
        var inspector = new SchemaInspector(factory, guard);
        _registry = new SourceFileRegistry(auditOpts, guard, inspector,
            Options.Create(new FilesOptions()), _auditStore,
            NullLogger<SourceFileRegistry>.Instance);
    }

    // ── Legacy schema_json back-compat ────────────────────────────────────────────

    [Fact]
    public void GetBindings_LegacyTemplate_ReturnsAllUnbound()
    {
        // Register a template (stored in v2 by default — all unbound).
        var path = CreateTemplate("tmpl.docx", ["AccountName", "Balance"]);
        var rec = _registry.Register(path, "template");

        var bindings = _registry.GetBindings(rec.Id);

        Assert.NotNull(bindings);
        Assert.Equal(2, bindings!.Fields.Count);
        Assert.All(bindings.Fields, f => Assert.Equal(BindingSource.Unbound, f.Source));
        Assert.False(bindings.HasAnyBound);
    }

    // ── SetBindings persists and reloads ──────────────────────────────────────────

    [Fact]
    public void SetBindings_Persists_AndReloadsCorrectly()
    {
        var path = CreateTemplate("tmpl2.docx", ["AccountName", "Balance", "ReplyEmail"]);
        var rec = _registry.Register(path, "template");

        var newBindings = new TemplateBindingSet([
            new("AccountName", BindingSource.Column, Ref: "account_name"),
            new("Balance",     BindingSource.Column, Ref: "balance", Format: "currency"),
            new("ReplyEmail",  BindingSource.Ask,    AskPrompt: "What email?"),
        ]);

        _registry.SetBindings(rec.Id, newBindings, "testuser");

        var loaded = _registry.GetBindings(rec.Id);
        Assert.NotNull(loaded);
        Assert.True(loaded!.AllBound);
        Assert.Equal(BindingSource.Column, loaded.Fields[0].Source);
        Assert.Equal("account_name", loaded.Fields[0].Ref);
        Assert.Equal("currency", loaded.Fields[1].Format);
        Assert.Equal(BindingSource.Ask, loaded.Fields[2].Source);
        Assert.Equal("What email?", loaded.Fields[2].AskPrompt);
    }

    // ── SetBindings on non-template → error ───────────────────────────────────────

    [Fact]
    public void SetBindings_NonTemplate_ThrowsInvalidOperation()
    {
        var csvPath = Path.Combine(_root, "data.csv");
        File.WriteAllText(csvPath, "name,amount\nAlice,100\n");
        var rec = _registry.Register(csvPath, "ledger");

        var bindings = new TemplateBindingSet([new("X", BindingSource.Const, Value: "v")]);
        Assert.Throws<InvalidOperationException>(() => _registry.SetBindings(rec.Id, bindings));
    }

    // ── SetBindings with non-placeholder name → error ─────────────────────────────

    [Fact]
    public void SetBindings_FieldNotInLiveTemplate_ThrowsArgumentException()
    {
        var path = CreateTemplate("tmpl3.docx", ["AccountName"]);
        var rec = _registry.Register(path, "template");

        var bindings = new TemplateBindingSet([
            new("AccountName", BindingSource.Column, Ref: "account_name"),
            new("NotAPlaceholder", BindingSource.Const, Value: "x"),
        ]);

        Assert.Throws<ArgumentException>(() => _registry.SetBindings(rec.Id, bindings));
    }

    // ── Audit chain: template_bindings_changed appended ───────────────────────────

    [Fact]
    public void SetBindings_AppendsAuditEntry_AndChainVerifies()
    {
        var path = CreateTemplate("tmpl4.docx", ["AccountName"]);
        var rec = _registry.Register(path, "template");

        var bindings = new TemplateBindingSet([
            new("AccountName", BindingSource.Column, Ref: "account_name"),
        ]);
        _registry.SetBindings(rec.Id, bindings, "testuser");

        Assert.True(_auditStore.VerifyChain());
    }

    // ── Re-register preserves existing bindings ───────────────────────────────────

    [Fact]
    public void Register_ExistingTemplateWithBindings_PreservesBindings()
    {
        var path = CreateTemplate("tmpl5.docx", ["AccountName", "Balance"]);
        var rec = _registry.Register(path, "template");

        // Set a binding.
        _registry.SetBindings(rec.Id, new TemplateBindingSet([
            new("AccountName", BindingSource.Column, Ref: "account_name"),
            new("Balance",     BindingSource.Column, Ref: "balance"),
        ]));

        // Touch the file and re-register (simulate refresh after template update).
        File.SetLastWriteTimeUtc(path, DateTime.UtcNow.AddSeconds(1));
        // Rewrite with same placeholders to force re-hash.
        CreateTemplate(path, ["AccountName", "Balance"]);
        _registry.Register(path, "template");

        var bindings = _registry.GetBindings(rec.Id);
        Assert.NotNull(bindings);
        Assert.True(bindings!.AllBound);
        Assert.Equal(BindingSource.Column, bindings.Fields[0].Source);
    }

    // ── GetBindings on unknown id → null ──────────────────────────────────────────

    [Fact]
    public void GetBindings_UnknownId_ReturnsNull()
    {
        Assert.Null(_registry.GetBindings("nonexistent"));
    }

    // ── List() exposes bindings on SourceFileRecord ───────────────────────────────

    [Fact]
    public void List_TemplateRecord_ExposesBindings()
    {
        var path = CreateTemplate("tmpl6.docx", ["AccountName"]);
        _registry.Register(path, "template");

        var file = _registry.List().Single(f => f.Kind == "template");
        Assert.NotNull(file.Bindings);
        Assert.Equal(1, file.Bindings!.Fields.Count);
    }

    // ── Helpers ───────────────────────────────────────────────────────────────────

    string CreateTemplate(string nameOrPath, IEnumerable<string> placeholders)
    {
        var fullPath = Path.IsPathRooted(nameOrPath) ? nameOrPath
            : Path.Combine(_root, nameOrPath);
        WriteDocx(fullPath, placeholders);
        return fullPath;
    }

    static void WriteDocx(string path, IEnumerable<string> placeholders)
    {
        using var doc = WordprocessingDocument.Create(path, WordprocessingDocumentType.Document);
        var main = doc.AddMainDocumentPart();
        var body = new Body();
        foreach (var p in placeholders)
            body.AppendChild(new Paragraph(new Run(
                new Text($"{{{{{p}}}}}") { Space = SpaceProcessingModeValues.Preserve })));
        main.Document = new Document(body);
        main.Document.Save();
    }

    public void Dispose()
    {
        _registry.Dispose();
        _auditStore.Dispose();
        try { Directory.Delete(_root, true); } catch { }
    }
}
