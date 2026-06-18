using System.Text.RegularExpressions;

namespace AuditorCopilot.Core.Matching;

/// <summary>Lowercase + split-on-non-alphanumeric tokenizer for fuzzy matching (§4.5).</summary>
public static partial class TokenNormalizer
{
    [GeneratedRegex(@"[^a-z0-9]+")]
    private static partial Regex Splitter();

    public static IReadOnlySet<string> Tokenize(string? s)
    {
        if (string.IsNullOrWhiteSpace(s)) return new HashSet<string>();
        return Splitter()
            .Split(s.ToLowerInvariant())
            .Where(t => t.Length > 0)
            .ToHashSet(StringComparer.Ordinal);
    }
}
