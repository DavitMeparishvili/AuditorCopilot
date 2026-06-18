namespace AuditorCopilot.Core.Normalization;

/// <summary>Outcome of normalizing a single raw cell (§4.2).</summary>
public sealed record NormalizeResult(decimal? Value, bool WasNormalized, string? FailureReason)
{
    public bool Succeeded => FailureReason is null;
    public static NormalizeResult Ok(decimal value, bool wasNormalized) => new(value, wasNormalized, null);
    public static NormalizeResult Failed(string reason) => new(null, false, reason);
}

/// <param name="DecimalMark">null = auto-detect.</param>
/// <param name="AllowPercent">strip a trailing '%' (rates/ratios, not monetary).</param>
/// <param name="CurrencySymbols">leading/trailing symbols stripped before parsing.</param>
public sealed record NormalizationOptions(
    char? DecimalMark,
    bool AllowPercent,
    IReadOnlySet<string> CurrencySymbols)
{
    public static NormalizationOptions Default { get; } = new(
        DecimalMark: null,
        AllowPercent: false,
        CurrencySymbols: new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "$", "£", "€", "¥", "₪", "₹", "CHF", "USD", "EUR", "GBP", "JPY"
        });
}

/// <summary>
/// Per-column normalization summary (§4.2). <see cref="FailedSamples"/> is capped at 5.
/// TotalRows = ParsedCount + FailedCount + ExcludedFooterCount.
/// </summary>
public sealed record NormalizationReport(
    string ColumnName,
    int TotalRows,
    int ParsedCount,
    int FailedCount,
    int ExcludedFooterCount,
    IReadOnlyList<string> FailedSamples);
