using AuditorCopilot.Infrastructure.Letters;
using DocumentFormat.OpenXml;
using DocumentFormat.OpenXml.Packaging;
using DocumentFormat.OpenXml.Wordprocessing;

namespace AuditorCopilot.Core.Tests.LetterGeneration;

public sealed class TemplateEngineTests : IDisposable
{
    readonly string _dir;
    readonly TemplateEngine _engine = new();

    public TemplateEngineTests()
    {
        _dir = Path.Combine(Path.GetTempPath(), "ac_te_" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(_dir);
    }

    // ─── GetPlaceholders ───────────────────────────────────────────────────────

    [Fact]
    public void GetPlaceholders_ReturnsAll8FromFixtureTemplate()
    {
        var path = CreateTemplate();
        var names = _engine.GetPlaceholders(path);
        Assert.Equal(
            new[] { "AccountName", "AccountRef", "Address", "AuditFirmName",
                    "Balance", "ConfirmationDeadline", "ContactName", "LetterDate" },
            names.OrderBy(n => n).ToArray());
    }

    [Fact]
    public void GetPlaceholders_EmptyDocReturnsEmptySet()
    {
        var path = CreateEmpty();
        Assert.Empty(_engine.GetPlaceholders(path));
    }

    [Fact]
    public void GetPlaceholders_NoPlaceholderSyntax_ReturnsEmpty()
    {
        var path = CreateDocWithText("Hello world, no curly braces here.");
        Assert.Empty(_engine.GetPlaceholders(path));
    }

    [Fact]
    public void GetPlaceholders_SplitAcrossRuns_CorrectlyDetected()
    {
        // Template with {{AccountName}} deliberately split across two runs.
        var path = CreateSplitRunTemplate();
        var names = _engine.GetPlaceholders(path);
        Assert.Contains("AccountName", names);
    }

    // ─── Generate ──────────────────────────────────────────────────────────────

    [Fact]
    public void Generate_AllFieldsProvided_OutputHasNoPlaceholders()
    {
        var template = CreateTemplate();
        var output = Path.Combine(_dir, "out.docx");
        var fields = AllFields();
        _engine.Generate(template, fields, output);
        Assert.Empty(_engine.GetPlaceholders(output));
    }

    [Fact]
    public void Generate_MissingRequiredField_ThrowsTemplateValidationException()
    {
        var template = CreateTemplate();
        var output = Path.Combine(_dir, "out.docx");
        var fields = AllFields();
        var reduced = new Dictionary<string, string>(fields);
        reduced.Remove("Balance");
        var ex = Assert.Throws<TemplateValidationException>(() =>
            _engine.Generate(template, reduced, output));
        Assert.Contains("Balance", ex.Message);
    }

    [Fact]
    public void Generate_ExtraField_SilentlyIgnored()
    {
        var template = CreateTemplate();
        var output = Path.Combine(_dir, "out.docx");
        var fields = new Dictionary<string, string>(AllFields()) { ["ExtraField"] = "extra" };
        _engine.Generate(template, fields, output);   // should not throw
        Assert.Empty(_engine.GetPlaceholders(output));
    }

    [Fact]
    public void Generate_SplitRunTemplate_CorrectlyReplaced()
    {
        var template = CreateSplitRunTemplate();
        var output = Path.Combine(_dir, "out_split.docx");
        _engine.Generate(template, new Dictionary<string, string> { ["AccountName"] = "Acme Corp" }, output);
        Assert.Empty(_engine.GetPlaceholders(output));
        var text = ExtractText(output);
        Assert.Contains("Acme Corp", text);
    }

    [Fact]
    public void Generate_SourceTemplateUnmodified()
    {
        var template = CreateTemplate();
        var hashBefore = HashFile(template);
        _engine.Generate(template, AllFields(), Path.Combine(_dir, "out.docx"));
        Assert.Equal(hashBefore, HashFile(template));
    }

    [Fact]
    public void Generate_OverwriteExistingFile_Succeeds()
    {
        var template = CreateTemplate();
        var output = Path.Combine(_dir, "out.docx");
        _engine.Generate(template, AllFields(), output);
        _engine.Generate(template, AllFields(), output);   // second call overwrites
        Assert.Empty(_engine.GetPlaceholders(output));
    }

    [Fact]
    public void Generate_OutputIsValidDocx()
    {
        var template = CreateTemplate();
        var output = Path.Combine(_dir, "out.docx");
        _engine.Generate(template, AllFields(), output);
        // OpenXML SDK can open it without throwing.
        using var doc = WordprocessingDocument.Open(output, isEditable: false);
        Assert.NotNull(doc.MainDocumentPart);
    }

    [Fact]
    public void Generate_Determinism_SameInputsSameBytesOutput()
    {
        var template = CreateTemplate();
        var out1 = Path.Combine(_dir, "out1.docx");
        var out2 = Path.Combine(_dir, "out2.docx");
        _engine.Generate(template, AllFields(), out1);
        _engine.Generate(template, AllFields(), out2);
        Assert.Equal(HashFile(out1), HashFile(out2));
    }

    // ─── Idempotency (consolidation runs internally during Generate) ───────────

    [Fact]
    public void Generate_CalledTwiceOnSplitTemplate_BothSucceed()
    {
        // Each Generate call runs consolidation; calling twice must not corrupt the template.
        var template = CreateSplitRunTemplate();
        var out1 = Path.Combine(_dir, "pass1.docx");
        var out2 = Path.Combine(_dir, "pass2.docx");
        _engine.Generate(template, new Dictionary<string, string> { ["AccountName"] = "Corp A" }, out1);
        _engine.Generate(template, new Dictionary<string, string> { ["AccountName"] = "Corp B" }, out2);
        Assert.Contains("Corp A", ExtractText(out1));
        Assert.Contains("Corp B", ExtractText(out2));
    }

    // ─── Helpers ───────────────────────────────────────────────────────────────

    static Dictionary<string, string> AllFields() => new()
    {
        ["AccountName"]          = "Acme Corp",
        ["AccountRef"]           = "AR-001",
        ["Balance"]              = "$25,000.00",
        ["Address"]              = "123 Main St",
        ["ContactName"]          = "John Smith",
        ["LetterDate"]           = "June 21, 2026",
        ["AuditFirmName"]        = "Test Audit Firm LLP",
        ["ConfirmationDeadline"] = "July 5, 2026",
    };

    // Creates the full 8-field template with all placeholders in a single run each.
    string CreateTemplate()
    {
        var path = Path.Combine(_dir, "template.docx");
        CreateDocxWithBody(path, body =>
        {
            AddPara(body, "Dear {{ContactName}},");
            AddPara(body, "We confirm the balance of {{Balance}} for account {{AccountRef}} — {{AccountName}}.");
            AddPara(body, "Address: {{Address}}");
            AddPara(body, "Date: {{LetterDate}}");
            AddPara(body, "Auditor: {{AuditFirmName}}");
            AddPara(body, "Deadline: {{ConfirmationDeadline}}");
        });
        return path;
    }

    // Creates a minimal docx — no placeholders.
    string CreateEmpty()
    {
        var path = Path.Combine(_dir, "empty.docx");
        CreateDocxWithBody(path, _ => { });
        return path;
    }

    string CreateDocWithText(string text)
    {
        var path = Path.Combine(_dir, "text.docx");
        CreateDocxWithBody(path, body => AddPara(body, text));
        return path;
    }

    // Creates a docx where {{AccountName}} is split across two adjacent runs with identical rPr.
    string CreateSplitRunTemplate()
    {
        var path = Path.Combine(_dir, "split.docx");
        CreateDocxWithBody(path, body =>
        {
            var para = new Paragraph();
            para.AppendChild(new Run(new Text("Dear ") { Space = SpaceProcessingModeValues.Preserve }));
            // Deliberately split {{AccountName}} across two runs with empty (identical) rPr.
            para.AppendChild(new Run(new Text("{{Account") { Space = SpaceProcessingModeValues.Preserve }));
            para.AppendChild(new Run(new Text("Name}}") { Space = SpaceProcessingModeValues.Preserve }));
            body.AppendChild(para);
        });
        return path;
    }

    static void CreateDocxWithBody(string path, Action<Body> fill)
    {
        using var doc = WordprocessingDocument.Create(path, WordprocessingDocumentType.Document);
        var main = doc.AddMainDocumentPart();
        var body = new Body();
        fill(body);
        main.Document = new Document(body);
        main.Document.Save();
    }

    static void AddPara(Body body, string text) =>
        body.AppendChild(new Paragraph(new Run(
            new Text(text) { Space = SpaceProcessingModeValues.Preserve })));

    static string ExtractText(string path)
    {
        using var doc = WordprocessingDocument.Open(path, false);
        return string.Concat(doc.MainDocumentPart!.Document.Body!.Descendants<Text>().Select(t => t.Text));
    }

    static string HashFile(string path)
    {
        using var s = File.OpenRead(path);
        return Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(s)).ToLowerInvariant();
    }

    public void Dispose()
    {
        try { Directory.Delete(_dir, true); } catch { }
    }
}
