using System.Text.Json;
using AuditorCopilot.Core.Agent;
using AuditorCopilot.Core.Matching;
using AuditorCopilot.Core.Models;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace AuditorCopilot.Core.Tools;

/// <summary>
/// Deterministic fuzzy-matching tool (§4.5). Wraps <see cref="FuzzyMatcher"/>; no LLM involvement
/// in scoring. Capped at 1,000 items per list — over-cap lists are truncated with a warning,
/// never a failure (§9 risk).
/// </summary>
public sealed class FindFuzzyMatchesTool(
    FuzzyMatcher matcher,
    IOptions<MatchingOptions> options,
    ILogger<FindFuzzyMatchesTool> logger) : IToolHandler
{
    const int MaxItems = 1000;
    readonly MatchingOptions _options = options.Value;

    public string ToolName => "find_fuzzy_matches";

    public ToolDefinition Definition => new(
        "find_fuzzy_matches",
        "Deterministically score fuzzy matches between two lists of strings (e.g. vendor names that " +
        "differ across files) using token-set Jaccard similarity. Returns a confidence per query value. " +
        "Use this instead of guessing whether two names refer to the same entity. You never compute the score yourself.",
        """
        {
          "type": "object",
          "properties": {
            "query_values":     { "type": "array", "items": { "type": "string" }, "description": "Values to find matches for (e.g. invoice vendor names)" },
            "candidate_values": { "type": "array", "items": { "type": "string" }, "description": "Values to match against (e.g. ledger vendor names)" },
            "threshold":        { "type": "number", "description": "Optional similarity threshold 0.0–1.0; defaults to the configured fuzzy threshold" }
          },
          "required": ["query_values", "candidate_values"]
        }
        """);

    public Task<string> ExecuteAsync(string argumentsJson, CancellationToken ct)
    {
        JsonElement args;
        try { args = JsonDocument.Parse(argumentsJson).RootElement; }
        catch { return Task.FromResult(JsonSerializer.Serialize(new { error = "Invalid JSON arguments" })); }

        var query = ReadStringArray(args, "query_values");
        var candidates = ReadStringArray(args, "candidate_values");

        double threshold = _options.FuzzyThreshold;
        if (args.TryGetProperty("threshold", out var tEl) && tEl.ValueKind == JsonValueKind.Number)
            threshold = tEl.GetDouble();

        query = Cap(query, "query_values");
        candidates = Cap(candidates, "candidate_values");

        var results = matcher.Match(query, candidates, threshold);

        var matches = results.Select(r => new
        {
            query_value = r.QueryValue,
            matched_value = r.MatchedValue,
            confidence = Math.Round(r.Confidence, 4),
            is_above_threshold = r.IsAboveThreshold
        }).ToList();

        return Task.FromResult(JsonSerializer.Serialize(new
        {
            threshold,
            matches,
            matched_count = results.Count(r => r.IsAboveThreshold),
            unmatched_count = results.Count(r => !r.IsAboveThreshold)
        }));
    }

    IReadOnlyList<string> Cap(IReadOnlyList<string> items, string name)
    {
        if (items.Count <= MaxItems) return items;
        logger.LogWarning("find_fuzzy_matches: {Name} has {Count} items, exceeding the {Max} cap — truncating.",
            name, items.Count, MaxItems);
        return items.Take(MaxItems).ToList();
    }

    static IReadOnlyList<string> ReadStringArray(JsonElement args, string name)
    {
        if (!args.TryGetProperty(name, out var el) || el.ValueKind != JsonValueKind.Array)
            return [];
        return el.EnumerateArray()
            .Select(x => x.ValueKind == JsonValueKind.String ? x.GetString() ?? "" : x.ToString())
            .ToList();
    }
}
