using AuditorCopilot.Core.LetterGeneration;
using AuditorCopilot.Infrastructure.Audit;
using AuditorCopilot.Infrastructure.Files;
using AuditorCopilot.Infrastructure.Letters;
using DocumentFormat.OpenXml;
using DocumentFormat.OpenXml.Packaging;
using DocumentFormat.OpenXml.Wordprocessing;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace AuditorCopilot.Infrastructure.Tests.Letters;

public sealed class DocumentGeneratorTests : IDisposable
{
    readonly string _root;
    readonly string _outputDir;
    readonly string _templatePath;
    readonly DocumentGenerator _generator;
    readonly GeneratedDocumentStore _store;
    readonly AuditStore _auditStore;

    public DocumentGeneratorTests()
    {
        _root = Path.Combine(Path.GetTempPath(), "ac_dg_" + Guid.NewGuid().ToString("N")[..8]);
        _outputDir = Path.Combine(_root, "output");
        Directory.CreateDirectory(_root);
        Directory.CreateDirectory(_outputDir);

        var dbPath = Path.Combine(_root, "audit.db");
        var auditOpts = Options.Create(new AuditOptions { DbPath = dbPath });
        _auditStore = new AuditStore(auditOpts, NullLogger<AuditStore>.Instance);
        new MigrationRunner(auditOpts, NullLogger<MigrationRunner>.Instance).Apply();
        _store = new GeneratedDocumentStore(auditOpts, _auditStore);

        var lettersOpts = Options.Create(new LettersOptions { MaxAccountsPerRun = 200 });
        _generator = new DocumentGenerator(
            new TemplateEngine(),
            _store,
            lettersOpts,
            NullLogger<DocumentGenerator>.Instance);

        _templatePath = Path.Combine(_root, "template.docx");
        CreateTemplate(_templatePath);
    }

    // ─── Happy path ────────────────────────────────────────────────────────────

    [Fact]
    public async Task GenerateAllAsync_SingleAccount_CreatesDocxFile()
    {
        var accounts = new[] { MakeAccount("AR-001", "Acme Corp", "$25,000.00") };
        var result = await _generator.GenerateAllAsync(
            _templatePath, "tid-1", accounts, _outputDir,
            "run-1", "user1", "model1", NoProgress(), default);

        Assert.Equal(1, result.GeneratedCount);
        Assert.Equal(0, result.SkippedCount);
        Assert.True(File.Exists(result.Documents[0].OutputPath));
    }

    [Fact]
    public async Task GenerateAllAsync_MultipleAccounts_CreatesAllDocxFiles()
    {
        var accounts = Enumerable.Range(1, 5)
            .Select(i => MakeAccount($"AR-{i:D3}", $"Corp {i}", $"${i * 10000}.00"))
            .ToArray();

        var result = await _generator.GenerateAllAsync(
            _templatePath, null, accounts, _outputDir,
            "run-2", "u", "m", NoProgress(), default);

        Assert.Equal(5, result.GeneratedCount);
        Assert.Equal(0, result.SkippedCount);
        foreach (var doc in result.Documents)
            Assert.True(File.Exists(doc.OutputPath));
    }

    [Fact]
    public async Task GenerateAllAsync_OutputFilesHaveNoPlaceholders()
    {
        var engine = new TemplateEngine();
        var result = await _generator.GenerateAllAsync(
            _templatePath, null, new[] { MakeAccount("AR-001", "Acme", "$1.00") },
            _outputDir, "run-3", "u", "m", NoProgress(), default);

        foreach (var doc in result.Documents)
            Assert.Empty(engine.GetPlaceholders(doc.OutputPath));
    }

    [Fact]
    public async Task GenerateAllAsync_PersistsRowsInStore()
    {
        var accounts = new[] { MakeAccount("AR-001", "Acme", "$1.00"), MakeAccount("AR-002", "Beta", "$2.00") };
        await _generator.GenerateAllAsync(
            _templatePath, "tfid", accounts, _outputDir,
            "run-4", "u", "m", NoProgress(), default);

        var rows = _store.GetByRunId("run-4");
        Assert.Equal(2, rows.Count);
        Assert.Equal(1, rows[0].Seq);
        Assert.Equal(2, rows[1].Seq);
    }

    [Fact]
    public async Task GenerateAllAsync_FileNamesContainAccountRef()
    {
        var result = await _generator.GenerateAllAsync(
            _templatePath, null, new[] { MakeAccount("AR-007", "MyCorp", "$5.00") },
            _outputDir, "run-5", "u", "m", NoProgress(), default);

        var filename = Path.GetFileName(result.Documents[0].OutputPath);
        Assert.Contains("AR-007", filename);
    }

    [Fact]
    public async Task GenerateAllAsync_FileHashStoredCorrectly()
    {
        var result = await _generator.GenerateAllAsync(
            _templatePath, null, new[] { MakeAccount("AR-001", "Acme", "$1.00") },
            _outputDir, "run-6", "u", "m", NoProgress(), default);

        var docId = result.Documents[0].DocId;
        var row = _store.GetById(docId);
        Assert.NotNull(row);
        Assert.Equal(ComputeHash(row.OutputPath), row.FileHash);
    }

    [Fact]
    public async Task GenerateAllAsync_TemplateHashStoredCorrectly()
    {
        var expectedHash = ComputeHash(_templatePath);
        var result = await _generator.GenerateAllAsync(
            _templatePath, null, new[] { MakeAccount("AR-001", "Acme", "$1.00") },
            _outputDir, "run-7", "u", "m", NoProgress(), default);

        var row = _store.GetById(result.Documents[0].DocId);
        Assert.Equal(expectedHash, row!.TemplateHash);
    }

    [Fact]
    public async Task GenerateAllAsync_ProgressReported()
    {
        var reports = new List<string>();
        var progress = new Progress<string>(s => reports.Add(s));
        var accounts = Enumerable.Range(1, 3)
            .Select(i => MakeAccount($"AR-{i}", $"Corp{i}", "$1.00"))
            .ToArray();

        await _generator.GenerateAllAsync(
            _templatePath, null, accounts, _outputDir,
            "run-8", "u", "m", progress, default);

        // Give progress events time to fire (Progress<T> uses SynchronizationContext).
        await Task.Delay(50);
        Assert.Equal(3, reports.Count);
    }

    [Fact]
    public async Task GenerateAllAsync_CancellationMidRun_Throws()
    {
        using var cts = new CancellationTokenSource();
        var accounts = Enumerable.Range(1, 100)
            .Select(i => MakeAccount($"AR-{i}", $"Corp{i}", "$1.00"))
            .ToArray();
        cts.Cancel();

        await Assert.ThrowsAsync<OperationCanceledException>(() =>
            _generator.GenerateAllAsync(
                _templatePath, null, accounts, _outputDir,
                "run-9", "u", "m", NoProgress(), cts.Token));
    }

    // ─── Sanitization / output path ────────────────────────────────────────────

    [Fact]
    public async Task GenerateAllAsync_SpecialCharsInName_Sanitized()
    {
        // AccountRef with spaces and slashes should be sanitized to underscores.
        var account = MakeAccount("AR 1/2", "Corp & Co.", "$1.00");
        var result = await _generator.GenerateAllAsync(
            _templatePath, null, new[] { account }, _outputDir,
            "run-10", "u", "m", NoProgress(), default);

        var filename = Path.GetFileName(result.Documents[0].OutputPath);
        Assert.DoesNotContain("/", filename);
        Assert.DoesNotContain("\\", filename);
        Assert.DoesNotContain("&", filename);
    }

    [Fact]
    public async Task GenerateAllAsync_OutputFolderCreatedIfMissing()
    {
        var newFolder = Path.Combine(_root, "nested", "output");
        Assert.False(Directory.Exists(newFolder));

        await _generator.GenerateAllAsync(
            _templatePath, null, new[] { MakeAccount("AR-001", "Acme", "$1.00") },
            newFolder, "run-11", "u", "m", NoProgress(), default);

        Assert.True(Directory.Exists(newFolder));
    }

    // ─── Helpers ───────────────────────────────────────────────────────────────

    static LetterAccount MakeAccount(string accountRef, string accountName, string balance) =>
        new()
        {
            MergeFields = new Dictionary<string, string>
            {
                ["AccountRef"]           = accountRef,
                ["AccountName"]          = accountName,
                ["Balance"]              = balance,
                ["Address"]              = "123 Main St",
                ["ContactName"]          = "John Smith",
                ["LetterDate"]           = "2026-06-21",
                ["AuditFirmName"]        = "Test Audit LLP",
                ["ConfirmationDeadline"] = "2026-07-05",
            }
        };

    static void CreateTemplate(string path)
    {
        using var doc = WordprocessingDocument.Create(path, WordprocessingDocumentType.Document);
        var main = doc.AddMainDocumentPart();
        var body = new Body();
        foreach (var text in new[]
        {
            "Dear {{ContactName}},",
            "Balance: {{Balance}} — Ref: {{AccountRef}} — {{AccountName}}",
            "Address: {{Address}}",
            "Date: {{LetterDate}}",
            "Auditor: {{AuditFirmName}}",
            "Deadline: {{ConfirmationDeadline}}",
        })
        {
            body.AppendChild(new Paragraph(new Run(
                new Text(text) { Space = SpaceProcessingModeValues.Preserve })));
        }
        main.Document = new Document(body);
        main.Document.Save();
    }

    static string ComputeHash(string path)
    {
        using var s = File.OpenRead(path);
        return Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(s)).ToLowerInvariant();
    }

    static IProgress<string> NoProgress() => new Progress<string>(_ => { });

    public void Dispose()
    {
        _store.Dispose();
        _auditStore.Dispose();
        try { Directory.Delete(_root, true); } catch { }
    }
}
