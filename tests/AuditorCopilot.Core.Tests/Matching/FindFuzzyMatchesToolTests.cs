using System.Text.Json;
using AuditorCopilot.Core.Matching;
using AuditorCopilot.Core.Tools;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace AuditorCopilot.Core.Tests.Matching;

public sealed class FindFuzzyMatchesToolTests
{
    static FindFuzzyMatchesTool Build(double threshold = 0.80)
    {
        var opts = Options.Create(new MatchingOptions { FuzzyThreshold = threshold });
        return new FindFuzzyMatchesTool(new FuzzyMatcher(), opts, NullLogger<FindFuzzyMatchesTool>.Instance);
    }

    [Fact]
    public async Task ReturnsMatchesAndUnmatchedCount()
    {
        var tool = Build();
        var args = JsonSerializer.Serialize(new
        {
            query_values = new[] { "Acme Corp", "Nonexistent Vendor" },
            candidate_values = new[] { "ACME CORP", "Beta LLC" }
        });
        var json = await tool.ExecuteAsync(args, CancellationToken.None);
        using var doc = JsonDocument.Parse(json);
        Assert.Equal(1, doc.RootElement.GetProperty("matched_count").GetInt32());
        Assert.Equal(1, doc.RootElement.GetProperty("unmatched_count").GetInt32());
    }

    [Fact]
    public async Task OverCapTruncatesWithoutFailing()
    {
        var tool = Build();
        var query = Enumerable.Range(0, 1001).Select(i => $"vendor{i}").ToArray();
        var args = JsonSerializer.Serialize(new { query_values = query, candidate_values = new[] { "vendor0" } });
        var json = await tool.ExecuteAsync(args, CancellationToken.None);
        using var doc = JsonDocument.Parse(json);
        // truncated to the 1000-item cap (warning logged, not a failure)
        Assert.Equal(1000, doc.RootElement.GetProperty("matches").GetArrayLength());
    }
}
