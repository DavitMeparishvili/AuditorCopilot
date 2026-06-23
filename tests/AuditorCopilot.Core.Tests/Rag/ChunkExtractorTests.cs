using AuditorCopilot.Core.Rag;

namespace AuditorCopilot.Core.Tests.Rag;

public sealed class ChunkExtractorTests
{
    static ExtractedDocument Lease() => new(
        [new ExtractedPage(1, string.Join('\n',
            "LEASE AGREEMENT",
            "1 Definitions",
            "This Lease is between Lessor and Lessee.",
            "4.2 Early Termination",
            "the Lessee may terminate this Lease upon ninety (90) days written notice subject to an early-termination penalty of $12,000",
            "7.1 Rent",
            "Rent is due monthly."), [])],
        1, "en", true);

    readonly ChunkExtractor _x = new(new WordTokenizer());

    [Fact]
    public void SegmentsAtClauseBoundaries_AndCapturesHeadings()
    {
        var parents = _x.Extract(Lease());
        var headings = parents.Select(p => p.Heading).ToList();

        Assert.Contains("4.2", headings);
        Assert.Contains("7.1", headings);
        Assert.All(parents, p => Assert.Equal(ChunkLevel.Parent, p.Level));
    }

    [Fact]
    public void Clause42_RecoversBodyAndPage()
    {
        var p42 = _x.Extract(Lease()).Single(p => p.Heading == "4.2");
        Assert.Contains("terminate", p42.Text);
        Assert.Contains("$12,000", p42.Text);
        Assert.Equal(1, p42.PageStart);
    }

    [Fact]
    public void NoHeadings_FallsBackToParagraphBlocks()
    {
        var doc = new ExtractedDocument(
            [new ExtractedPage(1, "alpha beta gamma\n\ndelta epsilon zeta", [])], 1, "en", true);
        var parents = new ChunkExtractor(new WordTokenizer()).Extract(doc);
        Assert.Equal(2, parents.Count);
    }

    [Fact]
    public void Deterministic_SameDocumentSameBoundaries()
    {
        var a = _x.Extract(Lease());
        var b = _x.Extract(Lease());
        Assert.Equal(a.Select(p => p.Heading + "|" + p.Text), b.Select(p => p.Heading + "|" + p.Text));
    }

    [Theory]
    [InlineData("4.2 Early Termination", "4.2")]
    [InlineData("4.2(b) Sub-clause text here", "4.2(b)")]
    [InlineData("Section 3 Scope", "Section 3")]
    [InlineData("EARLY TERMINATION", "EARLY TERMINATION")]
    [InlineData("This is an ordinary sentence.", null)]
    public void DetectHeading_Cases(string line, string? expected) =>
        Assert.Equal(expected, ChunkExtractor.DetectHeading(line));
}
