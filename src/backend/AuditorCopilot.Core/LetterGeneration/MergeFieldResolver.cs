using System.Globalization;

namespace AuditorCopilot.Core.LetterGeneration;

/// <summary>
/// Context passed to <see cref="MergeFieldResolver.Resolve"/> for non-column bindings (D42).
/// </summary>
public sealed record ResolveContext(
    DateOnly Today,
    IReadOnlyDictionary<string, string> ConfigConstants,
    IReadOnlyDictionary<string, string> AskAnswers);

/// <summary>Result of a resolve pass.</summary>
public sealed record ResolveResult(
    /// <summary>One merge-fields map per input row (one letter per account).</summary>
    IReadOnlyList<IReadOnlyDictionary<string, string>> Letters,
    /// <summary>Ask-type fields that have no answer yet (drives the agent question; not an error).</summary>
    IReadOnlyList<string> UnresolvedAsks,
    /// <summary>Hard errors: unbound fields, missing column refs, bad config keys.</summary>
    IReadOnlyList<string> Errors);

/// <summary>
/// Deterministically builds one merge-fields map per row from the template bindings + row data +
/// engagement context. The LLM never maps a column to a placeholder (D42).
///
/// Resolution rules (§4.2):
/// <list type="bullet">
///   <item>Column → rows[i][Ref]; Format=currency/$#,##0.00; date normalises; raw passes through.</item>
///   <item>Const  → Value if set, else ConfigConstants[Ref]; neither → error.</item>
///   <item>Today  → ctx.Today.AddDays(OffsetDays??0) formatted human-readable (or raw ISO if Format="raw").</item>
///   <item>Ask    → AskAnswers[Name] if present; else added to UnresolvedAsks (not an error).</item>
///   <item>Unbound → hard error (D45).</item>
/// </list>
/// Determinism: same inputs → identical output (byte-identical re-run check).
/// </summary>
public sealed class MergeFieldResolver
{
    public ResolveResult Resolve(
        TemplateBindingSet bindings,
        IReadOnlyList<IReadOnlyDictionary<string, string>> rows,
        ResolveContext ctx)
    {
        var errors = new List<string>();
        var unresolvedAsks = new SortedSet<string>(StringComparer.Ordinal); // sorted for determinism

        // 1. Unbound = hard error (D45).
        foreach (var f in bindings.Fields.Where(f => f.Source == BindingSource.Unbound))
            errors.Add($"field '{f.Name}' is unbound — configure a source in Template Parameters before generating");

        if (errors.Count > 0)
            return new ResolveResult([], [], errors);

        // 2. Resolve shared (non-Column) bindings once.
        var shared = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var b in bindings.Fields)
        {
            switch (b.Source)
            {
                case BindingSource.Const:
                    if (b.Value is not null)
                        shared[b.Name] = b.Value;
                    else if (b.Ref is not null && ctx.ConfigConstants.TryGetValue(b.Ref, out var cfgVal))
                        shared[b.Name] = cfgVal;
                    else
                        errors.Add($"const binding '{b.Name}': no inline value and config key '{b.Ref ?? "(none)"}' not found");
                    break;

                case BindingSource.Today:
                    shared[b.Name] = FormatDate(ctx.Today.AddDays(b.OffsetDays ?? 0), b.Format);
                    break;

                case BindingSource.Ask:
                    if (ctx.AskAnswers.TryGetValue(b.Name, out var ans))
                        shared[b.Name] = ans;
                    else
                        unresolvedAsks.Add(b.Name);
                    break;

                case BindingSource.Column:
                    break; // handled per-row below
            }
        }

        if (errors.Count > 0)
            return new ResolveResult([], [.. unresolvedAsks], errors);

        // Unresolved asks → no letters yet (caller will prompt the user).
        if (unresolvedAsks.Count > 0)
            return new ResolveResult([], [.. unresolvedAsks], []);

        // 3. Build per-row letters.
        var letters = new List<IReadOnlyDictionary<string, string>>(rows.Count);
        for (var i = 0; i < rows.Count; i++)
        {
            var row = rows[i];
            // SortedDictionary gives deterministic key order in the output.
            var mergeFields = new SortedDictionary<string, string>(StringComparer.Ordinal);

            foreach (var b in bindings.Fields)
            {
                if (b.Source == BindingSource.Column)
                {
                    var colRef = b.Ref ?? b.Name;
                    if (!row.TryGetValue(colRef, out var rawVal))
                    {
                        errors.Add($"letter {i + 1}: column '{colRef}' not found for field '{b.Name}'");
                        continue;
                    }
                    mergeFields[b.Name] = ApplyFormat(rawVal, b.Format);
                }
                else if (shared.TryGetValue(b.Name, out var sv))
                {
                    mergeFields[b.Name] = sv;
                }
                // Ask fields with answers are already in shared; absent ones are in unresolvedAsks (handled above).
            }

            letters.Add(mergeFields);
        }

        return new ResolveResult(errors.Count > 0 ? [] : letters, [], errors);
    }

    // ── Formatting ────────────────────────────────────────────────────────────────

    static string ApplyFormat(string value, string? format) => format?.ToLowerInvariant() switch
    {
        "currency" => TryFormatCurrency(value),
        "date"     => TryFormatDateValue(value),
        _          => value,
    };

    static string TryFormatCurrency(string value)
    {
        // Strip common accounting decorations before parsing.
        var clean = value.Trim().TrimStart('$').Replace(",", "");
        if (decimal.TryParse(clean, NumberStyles.Number | NumberStyles.AllowLeadingSign,
                CultureInfo.InvariantCulture, out var d))
            return d.ToString("$#,##0.00", CultureInfo.InvariantCulture);
        return value;
    }

    static string TryFormatDateValue(string value)
    {
        if (DateOnly.TryParse(value, CultureInfo.InvariantCulture, DateTimeStyles.None, out var d))
            return d.ToString("MMMM d, yyyy", CultureInfo.InvariantCulture);
        if (DateTime.TryParse(value, CultureInfo.InvariantCulture, DateTimeStyles.None, out var dt))
            return DateOnly.FromDateTime(dt).ToString("MMMM d, yyyy", CultureInfo.InvariantCulture);
        return value;
    }

    static string FormatDate(DateOnly date, string? format) =>
        string.Equals(format, "raw", StringComparison.OrdinalIgnoreCase)
            ? date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)
            : date.ToString("MMMM d, yyyy", CultureInfo.InvariantCulture);
}
