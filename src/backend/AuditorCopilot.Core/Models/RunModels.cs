namespace AuditorCopilot.Core.Models;

public enum RunStatus
{
    Running,
    ProposalsReady,
    DocumentsGenerated,
    AnswerReady,            // Phase 4 (D57): answer_question validated → terminal cited answer
    CompletedWithMessage,
    HaltedStepLimit,
    HaltedLoopDetected,
    HaltedToolFailure,
    HaltedMalformedOutput,
    Cancelled,
    FailedLlmUnreachable,
    Failed
}

public sealed record SelectionData(
    string Workbook,
    string Sheet,
    string RangeA1,
    bool HasHeaders,
    IReadOnlyList<IReadOnlyList<object?>> Values);

public sealed record ColumnInfo(string Name, string OriginalHeader, string ColumnLetter, string InferredType, int UnparseableCount);

/// <summary>A CSV file available in the engagement folder, with its inferred column names.</summary>
public sealed record EngagementFileInfo(string FileName, IReadOnlyList<string> Columns);

public sealed record SelectionSchema(
    IReadOnlyList<ColumnInfo> Columns,
    int RowCount,
    string RangeA1,
    string Sheet,
    string Workbook);

public sealed record ToolCallTrace(string CallId, string ToolName, string ArgumentsJson, string ResultJson, long ElapsedMs);

public sealed record RunResult(
    string RunId,
    RunStatus Status,
    IReadOnlyList<Proposal>? Proposals,
    string? Message,
    TokenUsage TotalUsage,
    IReadOnlyList<ToolCallTrace> Trace,
    string SystemPromptHash,
    Core.LetterGeneration.DocumentGenerationResult? GeneratedDocuments = null,
    Core.Rag.AnswerResult? Answer = null);  // Phase 4 (D57): set when Status == AnswerReady
