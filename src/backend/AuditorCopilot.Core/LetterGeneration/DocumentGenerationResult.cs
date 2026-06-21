namespace AuditorCopilot.Core.LetterGeneration;

/// <summary>Summary returned by generate_confirmation_letters tool and carried in RunResult.</summary>
public sealed record DocumentGenerationResult(
    IReadOnlyList<GeneratedDocumentSummary> Documents,
    IReadOnlyList<SkippedDocument> Skipped,
    string OutputFolder)
{
    public int GeneratedCount => Documents.Count;
    public int SkippedCount   => Skipped.Count;
}

public sealed record GeneratedDocumentSummary(
    string DocId,
    string AccountName,
    string Balance,
    string OutputPath);

public sealed record SkippedDocument(
    string AccountName,
    string Reason);
