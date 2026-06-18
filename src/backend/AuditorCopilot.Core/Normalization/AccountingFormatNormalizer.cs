using System.Globalization;
using System.Text.RegularExpressions;

namespace AuditorCopilot.Core.Normalization;

/// <summary>
/// Full accounting-format normalization pass (§4.2). Supersedes Phase 1's best-effort
/// heuristic. Pure, deterministic, no I/O — same input always yields the same result.
/// </summary>
public sealed partial class AccountingFormatNormalizer
{
    [GeneratedRegex(@"^\s*(grand\s+total|subtotal|total|sum|balance)\b", RegexOptions.IgnoreCase)]
    private static partial Regex FooterRegex();

    /// <summary>
    /// A row is a footer candidate if the amount cell starts with a subtotal keyword, OR every
    /// other (string) column in the row is empty while the amount cell is non-empty (§4.2).
    /// </summary>
    public static bool IsFooterRow(string? amountRaw, IEnumerable<string?> otherColumns)
    {
        if (!string.IsNullOrWhiteSpace(amountRaw) && FooterRegex().IsMatch(amountRaw))
            return true;

        // Second branch only applies when there ARE other columns and all of them are empty
        // (a bare amount on an otherwise-blank row). With no other columns provided, this branch
        // must not fire — otherwise every value would be misclassified as a footer.
        var others = otherColumns as IReadOnlyList<string?> ?? otherColumns.ToList();
        var hasAmount = !string.IsNullOrWhiteSpace(amountRaw);
        return hasAmount && others.Count > 0 && others.All(string.IsNullOrWhiteSpace);
    }

    public NormalizeResult TryNormalize(string? raw, NormalizationOptions opts)
    {
        if (raw is null) return NormalizeResult.Failed("null");
        var s = raw.Trim();
        if (s.Length == 0) return NormalizeResult.Failed("empty");

        var changed = false;

        // Step 1: strip leading/trailing currency symbols (longest first so "CHF" beats "$").
        foreach (var sym in opts.CurrencySymbols.OrderByDescending(x => x.Length))
        {
            if (s.StartsWith(sym, StringComparison.OrdinalIgnoreCase))
            { s = s[sym.Length..].Trim(); changed = true; }
            if (s.EndsWith(sym, StringComparison.OrdinalIgnoreCase))
            { s = s[..^sym.Length].Trim(); changed = true; }
        }

        // Trailing credit/debit annotations (e.g. "1,234.56 CR"). Treated as non-signing
        // annotations in Phase 2 — stripped without changing sign (deterministic, documented).
        foreach (var ann in new[] { " CR", " DR", "CR", "DR" })
        {
            if (s.EndsWith(ann, StringComparison.OrdinalIgnoreCase))
            { s = s[..^ann.Length].Trim(); changed = true; break; }
        }

        if (s.Length == 0) return NormalizeResult.Failed("currency symbol only");

        // Step 2: accounting brackets → negative. Handles internal whitespace "(  500  )".
        var negative = false;
        if (s.StartsWith('(') && s.EndsWith(')'))
        {
            s = s[1..^1].Trim();
            negative = true;
            changed = true;
        }

        // Step 5 (early): trailing percent.
        if (s.EndsWith('%'))
        {
            if (!opts.AllowPercent) return NormalizeResult.Failed("percent not allowed");
            s = s[..^1].Trim();
            changed = true;
        }

        // Step 3: determine the decimal mark.
        char? decimalMark = opts.DecimalMark;
        if (decimalMark is null)
        {
            var detect = DetectDecimalMark(s);
            if (detect.Ambiguous) return NormalizeResult.Failed("ambiguous format");
            decimalMark = detect.Mark; // may be null → integer, no decimal mark
        }

        // Step 4: strip thousands separators (every grouping char that is not the decimal mark),
        // and normalize the decimal mark to '.'. Also drop any internal whitespace grouping.
        var sb = new System.Text.StringBuilder(s.Length);
        foreach (var ch in s)
        {
            if (ch == ' ') { changed = true; continue; }
            if (ch == ',' || ch == '.')
            {
                if (decimalMark.HasValue && ch == decimalMark.Value) { sb.Append('.'); if (ch != '.') changed = true; }
                else { changed = true; /* thousands separator → drop */ }
            }
            else sb.Append(ch);
        }
        var cleaned = sb.ToString();

        // Step 6: parse.
        if (!decimal.TryParse(cleaned,
                NumberStyles.AllowDecimalPoint | NumberStyles.AllowLeadingSign,
                CultureInfo.InvariantCulture, out var value))
            return NormalizeResult.Failed($"unparseable: '{raw.Trim()}'");

        if (negative) value = -value;
        return NormalizeResult.Ok(value, changed);
    }

    /// <summary>
    /// Auto-detects which of '.'/',' is the decimal mark. A lone separator followed by exactly
    /// three digits (e.g. "1,234" / "1.234") is genuinely ambiguous between a decimal mark and a
    /// thousands separator and is reported as such (§5/§6). Returns Mark=null for an integer.
    /// </summary>
    static (char? Mark, bool Ambiguous) DetectDecimalMark(string s)
    {
        int lastComma = s.LastIndexOf(','), lastDot = s.LastIndexOf('.');
        bool hasComma = lastComma >= 0, hasDot = lastDot >= 0;

        if (hasComma && hasDot)
            return (lastComma > lastDot ? ',' : '.', false);   // rightmost wins; other = thousands

        if (!hasComma && !hasDot)
            return (null, false);                               // integer

        char sep = hasComma ? ',' : '.';
        int firstIdx = s.IndexOf(sep), lastIdx = hasComma ? lastComma : lastDot;
        if (firstIdx != lastIdx)
            return (null, true);                                // multiple of the lone separator → ambiguous

        // single separator: ambiguous only when it groups exactly 3 trailing digits with a leading digit.
        int trailing = s.Length - lastIdx - 1;
        bool leadingDigit = lastIdx > 0 && char.IsDigit(s[lastIdx - 1]);
        bool allTrailingDigits = trailing > 0 && s.Skip(lastIdx + 1).All(char.IsDigit);
        if (trailing == 3 && leadingDigit && allTrailingDigits)
            return (null, true);

        return (sep, false);
    }

    /// <summary>
    /// Normalizes a whole amount column. Footer rows (detected via <paramref name="footerFlags"/>,
    /// one entry per row, or null to skip footer detection) are excluded and counted separately;
    /// the aligned output has <c>null</c> for footer and unparseable rows. Never silently drops.
    /// </summary>
    public (IReadOnlyList<decimal?> Values, NormalizationReport Report) NormalizeColumn(
        string columnName,
        IReadOnlyList<string?> rawValues,
        NormalizationOptions opts,
        IReadOnlyList<bool>? footerFlags = null)
    {
        var values = new decimal?[rawValues.Count];
        int parsed = 0, failed = 0, footers = 0;
        var failedSamples = new List<string>();

        for (var i = 0; i < rawValues.Count; i++)
        {
            var raw = rawValues[i];
            bool isFooter = footerFlags is not null
                ? footerFlags[i]
                : IsFooterRow(raw, []);   // amount-keyword footers detectable from the value alone

            if (isFooter) { values[i] = null; footers++; continue; }

            var r = TryNormalize(raw, opts);
            if (r.Succeeded) { values[i] = r.Value; parsed++; }
            else
            {
                values[i] = null;
                failed++;
                if (failedSamples.Count < 5)
                    failedSamples.Add(raw ?? "<null>");
            }
        }

        return (values, new NormalizationReport(columnName, rawValues.Count, parsed, failed, footers, failedSamples));
    }
}
