namespace AuditorCopilot.Core.Matching;

/// <summary>Phase 2 fuzzy-matching configuration (§4.11, D22). Bound from "Matching".</summary>
public sealed class MatchingOptions
{
    /// <summary>D22 — token-set Jaccard threshold. Must be 0.0–1.0.</summary>
    public double FuzzyThreshold { get; set; } = 0.80;
}
