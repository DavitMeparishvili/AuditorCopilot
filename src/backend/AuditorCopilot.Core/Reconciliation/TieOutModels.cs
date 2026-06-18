namespace AuditorCopilot.Core.Reconciliation;

/// <summary>Config for a tie-out run (§4.7). Thresholds come from <see cref="ReconciliationOptions"/>.</summary>
public sealed record TieOutConfig(
    decimal RoundingTolerance,
    decimal? MaterialityThreshold,
    string AmountColumn = "amount");

/// <summary>
/// Lightweight (old_value, new_value) view of one approved proposal in a run, read from the
/// audit log (§4.7). Used only to compute the "explained" delta (D28).
/// </summary>
public sealed record ApprovedProposalSummary(string OldValue, string NewValue);

public sealed record TieOutResult
{
    public required decimal LedgerTotal { get; init; }
    public required decimal BankTotal { get; init; }
    public required decimal Explained { get; init; }
    public required decimal Unexplained { get; init; }
    public required bool ArithmeticTiesOut { get; init; }
    public decimal? WpTotal { get; init; }
    public required string WpStatus { get; init; }            // verified | mismatch | unverified
    public required bool UnexplainedAboveMateriality { get; init; }
    public required string MaterialityStatus { get; init; }   // configured | unconfigured
}

/// <summary>
/// Core-side abstraction over a guarded, normalization-UDF-enabled DuckDB scalar query.
/// Implemented in Infrastructure (keeps Core free of DuckDB refs).
/// </summary>
public interface ILedgerDecimalQuery
{
    Task<decimal> RunDecimalQueryAsync(string sql, CancellationToken ct);
}
