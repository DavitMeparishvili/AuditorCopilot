using System.Security.Cryptography;
using System.Text.Json;
using AuditorCopilot.Core.LetterGeneration;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace AuditorCopilot.Infrastructure.Letters;

/// <summary>
/// Orchestrates per-account .docx generation (§4.4): copy template, merge fields, hash, audit.
/// Called by <see cref="GenerateConfirmationLettersTool"/> after validation passes.
/// </summary>
public sealed class DocumentGenerator(
    TemplateEngine engine,
    GeneratedDocumentStore store,
    IOptions<LettersOptions> lettersOptions,
    ILogger<DocumentGenerator> logger)
{
    readonly LettersOptions _options = lettersOptions.Value;

    public async Task<DocumentGenerationResult> GenerateAllAsync(
        string templatePath,
        string? templateFileId,
        IReadOnlyList<LetterAccount> accounts,
        string outputFolder,
        string runId,
        string userId,
        string modelUsed,
        IProgress<string> progress,
        CancellationToken ct)
    {
        Directory.CreateDirectory(outputFolder);

        // Compute template hash once before the loop (D33 — stored per document for auditability).
        var templateHash = ComputeFileHash(templatePath);

        var generated = new List<GeneratedDocumentSummary>();
        var skipped   = new List<SkippedDocument>();

        for (var i = 0; i < accounts.Count; i++)
        {
            ct.ThrowIfCancellationRequested();
            var account = accounts[i];
            var seq = i + 1;
            var accountName = account.MergeFields.GetValueOrDefault("AccountName", $"Account_{seq}");

            progress.Report($"Generating letter {seq}/{accounts.Count} — {accountName}…");

            var outputPath = BuildOutputPath(outputFolder, account, seq);

            // Path canonicalization check — must be inside output folder (which is inside engagement root).
            var canonicalOutput = Path.GetFullPath(outputPath);
            var canonicalFolder = Path.GetFullPath(outputFolder).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            if (!canonicalOutput.StartsWith(canonicalFolder + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)
                && !string.Equals(canonicalOutput, canonicalFolder, StringComparison.OrdinalIgnoreCase))
            {
                throw new UnauthorizedAccessException(
                    $"Output path '{canonicalOutput}' is outside the output folder '{canonicalFolder}'.");
            }

            try
            {
                engine.Generate(templatePath, account.MergeFields, outputPath);
                var fileHash = ComputeFileHash(outputPath);

                var doc = new GeneratedDocument
                {
                    Id             = Guid.NewGuid().ToString(),
                    RunId          = runId,
                    Seq            = seq,
                    AccountName    = accountName,
                    Balance        = account.MergeFields.GetValueOrDefault("Balance", ""),
                    TemplateFileId = templateFileId,
                    TemplateHash   = templateHash,
                    OutputPath     = outputPath,
                    FileHash       = fileHash,
                    GeneratedAt    = DateTimeOffset.UtcNow.ToString("o"),
                    MergeFieldsJson = JsonSerializer.Serialize(account.MergeFields),
                };

                await store.AppendAsync(doc, templatePath, modelUsed, userId, ct);
                generated.Add(new GeneratedDocumentSummary(doc.Id, accountName, doc.Balance, outputPath));
            }
            catch (OperationCanceledException) { throw; }
            catch (UnauthorizedAccessException) { throw; }
            catch (Exception ex)
            {
                logger.LogWarning(ex, "Failed to generate letter for {AccountName}", accountName);
                skipped.Add(new SkippedDocument(accountName, ex.Message));
            }
        }

        return new DocumentGenerationResult(generated, skipped, outputFolder);
    }

    private static string BuildOutputPath(string folder, LetterAccount account, int seq)
    {
        var accountRef  = Sanitize(account.MergeFields.GetValueOrDefault("AccountRef",  $"acct{seq}"));
        var accountName = Sanitize(account.MergeFields.GetValueOrDefault("AccountName", $"account{seq}"));
        var date        = Sanitize(account.MergeFields.GetValueOrDefault("LetterDate",  DateTimeOffset.UtcNow.ToString("yyyy-MM-dd")));
        var name = $"{accountRef}_{accountName}_{date}.docx";
        if (name.Length > 200) name = name[..200];
        return Path.Combine(folder, name);
    }

    private static string Sanitize(string s)
    {
        var result = System.Text.RegularExpressions.Regex.Replace(s, @"[^a-zA-Z0-9_\-]", "_");
        return result.Length > 80 ? result[..80] : result;
    }

    internal static string ComputeFileHash(string path)
    {
        using var stream = File.OpenRead(path);
        var bytes = SHA256.HashData(stream);
        return Convert.ToHexString(bytes).ToLowerInvariant();
    }
}
