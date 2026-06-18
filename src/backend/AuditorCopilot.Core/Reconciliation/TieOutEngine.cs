using System.Globalization;

namespace AuditorCopilot.Core.Reconciliation;

/// <summary>
/// Post-reconciliation adjusted-balance tie-out (§8.2 Mechanism 6, §4.7). Deterministic
/// arithmetic — not an agent run, and exempt from the run-lock (§16.1).
/// </summary>
public sealed class TieOutEngine(ILedgerDecimalQuery duck)
{
    public async Task<TieOutResult> RunAsync(
        string ledgerPath,
        string bankPath,
        IReadOnlyList<ApprovedProposalSummary> approvedProposals,
        decimal? workingPaperTotal,
        TieOutConfig config,
        CancellationToken ct = default)
    {
        var col = config.AmountColumn;
        var ledgerTotal = await duck.RunDecimalQueryAsync(
            $"SELECT SUM(normalize_amount(CAST({col} AS VARCHAR))) FROM read_csv_auto('{ledgerPath}')", ct);
        var bankTotal = await duck.RunDecimalQueryAsync(
            $"SELECT SUM(normalize_amount(CAST({col} AS VARCHAR))) FROM read_csv_auto('{bankPath}')", ct);

        // D28: explained = Σ (new_value − old_value) for all approved proposals in the run.
        decimal explained = 0m;
        foreach (var p in approvedProposals)
            explained += ParseMoney(p.NewValue) - ParseMoney(p.OldValue);

        var unexplained = ledgerTotal + explained - bankTotal;

        var wpStatus = workingPaperTotal.HasValue
            ? (Math.Abs(workingPaperTotal.Value - ledgerTotal) <= config.RoundingTolerance ? "verified" : "mismatch")
            : "unverified";  // D25

        return new TieOutResult
        {
            LedgerTotal = ledgerTotal,
            BankTotal = bankTotal,
            Explained = explained,
            Unexplained = unexplained,
            ArithmeticTiesOut = Math.Abs(unexplained) <= config.RoundingTolerance,
            WpTotal = workingPaperTotal,
            WpStatus = wpStatus,
            UnexplainedAboveMateriality =
                config.MaterialityThreshold.HasValue &&
                Math.Abs(unexplained) > config.MaterialityThreshold.Value,
            MaterialityStatus = config.MaterialityThreshold.HasValue ? "configured" : "unconfigured"
        };
    }

    static decimal ParseMoney(string raw)
    {
        if (decimal.TryParse(raw, NumberStyles.Number | NumberStyles.AllowLeadingSign,
                CultureInfo.InvariantCulture, out var v))
            return v;
        throw new InvalidOperationException(
            $"Tie-out requires monetary proposals: cannot parse '{raw}' as a decimal (D28).");
    }
}
