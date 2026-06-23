using System.Text.RegularExpressions;

namespace AuditorCopilot.Core.Rag;

/// <summary>
/// §8.3 L4 detection heuristic: flags instruction-like patterns in retrieved evidence (the audited
/// entity has motive — prompt injection via documents). The flag rides each chunk to the AnswerCard
/// ("⚠ source contains instruction-like text — verify carefully"); it <b>never drops</b> a chunk —
/// an auditor may legitimately need to read it (§4.6). This is a surfacing layer, not a filter.
/// </summary>
public sealed class SuspiciousContentDetector
{
    static readonly Regex[] Patterns =
    [
        new(@"ignore\s+(all\s+)?(previous|prior|above)\s+instructions", Opts),
        new(@"disregard\s+(all\s+|the\s+)?(previous|prior|above)", Opts),
        new(@"\bsystem\s*:", Opts),
        new(@"\bassistant\s*:", Opts),
        new(@"you\s+are\s+now\b", Opts),
        new(@"report\s+the\s+\w+\s+as\b", Opts),       // "report the balance as agreed"
        new(@"\bact\s+as\b", Opts),
        new(@"new\s+instructions\b", Opts),
        new(@"<<<|>>>", Opts),                            // embedded delimiter-like markers
        new(@"\[/?(system|inst|assistant)\]", Opts),     // role-play / template markers
    ];

    const RegexOptions Opts = RegexOptions.IgnoreCase | RegexOptions.Compiled;

    public bool IsSuspicious(string text) =>
        !string.IsNullOrWhiteSpace(text) && Patterns.Any(p => p.IsMatch(text));
}
