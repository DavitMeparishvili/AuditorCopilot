namespace AuditorCopilot.Core.Models;

public sealed record ProposalTarget(string Workbook, string Sheet, string Cell);

public sealed record CitationData(string File, string FullPath, string Sql, string RowRange);
public sealed record CitationSelection(string Sheet, string Cells);

public sealed record Citation(string Kind, CitationData? Data = null, CitationSelection? Selection = null);

public sealed record Proposal(
    string ProposalId,
    string RunId,
    string Action,
    ProposalTarget Target,
    string ValueKind,
    string OldValue,
    string NewValue,
    string Reasoning,
    IReadOnlyList<Citation> Citations);

public sealed record ProposalValidationError(string ProposalId, string Code, string Message);
