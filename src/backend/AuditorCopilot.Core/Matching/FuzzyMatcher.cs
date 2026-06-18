namespace AuditorCopilot.Core.Matching;

public sealed record FuzzyMatchResult(
    string QueryValue,
    string? MatchedValue,
    double Confidence,
    bool IsAboveThreshold);

/// <summary>
/// Token-set Jaccard similarity matcher (§4.5, D22). Owned implementation, no external library.
/// Deterministic: identical inputs always produce identical scores.
/// </summary>
public sealed class FuzzyMatcher
{
    /// <summary>Jaccard similarity of the two token sets → [0.0, 1.0].</summary>
    public double Score(string a, string b)
    {
        var ta = TokenNormalizer.Tokenize(a);
        var tb = TokenNormalizer.Tokenize(b);
        if (ta.Count == 0 && tb.Count == 0) return 1.0;
        if (ta.Count == 0 || tb.Count == 0) return 0.0;
        int intersection = ta.Count(tb.Contains);
        int union = ta.Count + tb.Count - intersection;
        return (double)intersection / union;
    }

    /// <summary>
    /// For each query item, finds the best-scoring candidate. Returns one result per query item
    /// (matched or not). Ties resolve to the earliest candidate (stable, deterministic).
    /// </summary>
    public IReadOnlyList<FuzzyMatchResult> Match(
        IReadOnlyList<string> query,
        IReadOnlyList<string> candidates,
        double threshold)
    {
        var results = new List<FuzzyMatchResult>(query.Count);
        foreach (var q in query)
        {
            string? bestCandidate = null;
            double bestScore = 0.0;
            foreach (var c in candidates)
            {
                var score = Score(q, c);
                if (score > bestScore)
                {
                    bestScore = score;
                    bestCandidate = c;
                }
            }
            results.Add(new FuzzyMatchResult(q, bestCandidate, bestScore, bestScore >= threshold));
        }
        return results;
    }
}
