namespace AuditorCopilot.Core.Reconciliation;

/// <summary>
/// Phase 2 reconciliation/tie-out configuration (§4.11, D23/D24).
/// Bound from the "Reconciliation" config section.
/// </summary>
public sealed class ReconciliationOptions
{
    /// <summary>D24 — arithmetic identity threshold. Must be &gt; 0.</summary>
    public decimal RoundingTolerance { get; set; } = 0.01m;

    /// <summary>
    /// D24 — materiality threshold. Null = "unconfigured" (not fatal). If present, must be &gt; 0.
    /// </summary>
    public decimal? MaterialityThreshold { get; set; }

    /// <summary>D23 — N in DECIMAL(28,N). Must be 0–10.</summary>
    public int CurrencyScale { get; set; } = 2;
}
