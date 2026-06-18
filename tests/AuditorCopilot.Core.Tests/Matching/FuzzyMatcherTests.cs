using System.Text.Json;
using AuditorCopilot.Core.Matching;

namespace AuditorCopilot.Core.Tests.Matching;

public sealed class FuzzyMatcherTests
{
    readonly FuzzyMatcher _m = new();

    [Fact] public void IdenticalStringsScoreOne() => Assert.Equal(1.0, _m.Score("Acme Corp", "Acme Corp"));
    [Fact] public void BothEmptyScoreOne() => Assert.Equal(1.0, _m.Score("", ""));
    [Fact] public void OneEmptyScoreZero() => Assert.Equal(0.0, _m.Score("Acme", ""));
    [Fact] public void CaseAndPunctuationIgnored() => Assert.Equal(1.0, _m.Score("ACME, Corp.", "acme corp"));
    [Fact] public void ReorderedTokensScoreOne() => Assert.Equal(1.0, _m.Score("Acme Corp Holdings", "Holdings Acme Corp"));

    [Fact]
    public void SingleTokenTypoScoresZero()
    {
        // Token-set Jaccard treats "smithe" and "smith" as distinct tokens.
        var s = _m.Score("smithe", "smith");
        Assert.Equal(0.0, s);
    }

    [Fact]
    public void PartialOverlapScoresBetween()
    {
        var s = _m.Score("First National Bank of Texas", "First National Bank Texas");
        Assert.Equal(0.80, s, 3);
    }

    [Fact]
    public void DeterministicAcrossManyCalls()
    {
        for (var i = 0; i < 100; i++)
            Assert.Equal(0.80, _m.Score("First National Bank of Texas", "First National Bank Texas"), 3);
    }

    [Fact]
    public void GoldenFuzzyFixtureMatches()
    {
        var query = ReadColumn(TestFixtures.Golden("fuzzy", "invoice_names.csv"));
        var candidates = ReadColumn(TestFixtures.Golden("fuzzy", "ledger_names.csv"));

        using var doc = JsonDocument.Parse(File.ReadAllText(TestFixtures.Golden("fuzzy", "expected_matches.json")));
        var threshold = doc.RootElement.GetProperty("threshold").GetDouble();
        var expected = doc.RootElement.GetProperty("expected");

        var results = _m.Match(query, candidates, threshold);
        Assert.Equal(query.Count, results.Count);

        int above = 0, below = 0;
        var byQuery = results.ToDictionary(r => r.QueryValue);
        foreach (var e in expected.EnumerateArray())
        {
            var q = e.GetProperty("query").GetString()!;
            var expConf = e.GetProperty("confidence").GetDouble();
            var expAbove = e.GetProperty("above").GetBoolean();
            var r = byQuery[q];

            Assert.Equal(expAbove, r.IsAboveThreshold);
            Assert.True(Math.Abs(r.Confidence - expConf) <= 0.02,
                $"{q}: confidence {r.Confidence:0.###} vs expected {expConf:0.###}");
            if (expAbove)
            {
                above++;
                Assert.Equal(e.GetProperty("matched_value").GetString(), r.MatchedValue);
            }
            else below++;
        }
        Assert.Equal(15, above);
        Assert.Equal(5, below);
    }

    static List<string> ReadColumn(string path) =>
        File.ReadAllLines(path).Skip(1).Where(l => l.Length > 0).ToList();
}
