using AuditorCopilot.Core.Rag;
using AuditorCopilot.Infrastructure.Rag;
using UglyToad.PdfPig.Writer;

namespace AuditorCopilot.Infrastructure.Tests.Rag;

public sealed class PdfPigExtractorTests
{
    static string Golden(string name) => Path.Combine(FindFixtures(), "golden", "rag", name);

    readonly PdfPigExtractor _x = new();

    static string Norm(string s) => string.Join(' ', s.Split([' ', '\n', '\r', '\t'], StringSplitOptions.RemoveEmptyEntries));

    [Fact]
    public void Probe_Lease_ReportsPagesLanguageAndTextLayer()
    {
        var probe = _x.Probe(Golden("lease.pdf"));
        Assert.True(probe.PageCount >= 1);
        Assert.Equal("en", probe.Language);
        Assert.True(probe.HasTextLayer);
    }

    [Fact]
    public void Extract_RecoversClause42_AndWordBoxes()
    {
        var doc = _x.Extract(Golden("lease.pdf"));
        Assert.True(doc.HasTextLayer);
        Assert.All(doc.Pages, p => Assert.False(string.IsNullOrWhiteSpace(p.Text)));

        var allText = Norm(string.Join(' ', doc.Pages.Select(p => p.Text)));
        Assert.Contains("Lessee may terminate this Lease", allText);
        Assert.Contains("$12,000", allText);

        // Word-level bounding boxes are present for citation highlighting.
        var words = doc.Pages.SelectMany(p => p.Words).ToList();
        Assert.NotEmpty(words);
        Assert.Contains(words, w => w.X1 > w.X0 && w.Y1 > w.Y0);
    }

    [Fact]
    public void Extract_ImageOnlyPdf_HasNoTextLayer()
    {
        // A page with no text → no extractable text layer (scanned/image PDF surrogate).
        var path = Path.Combine(Path.GetTempPath(), "ac_empty_" + Guid.NewGuid().ToString("N")[..8] + ".pdf");
        var builder = new PdfDocumentBuilder();
        builder.AddPage(595, 842);
        File.WriteAllBytes(path, builder.Build());
        try
        {
            Assert.False(_x.Probe(path).HasTextLayer);
            Assert.False(_x.Extract(path).HasTextLayer);
        }
        finally { File.Delete(path); }
    }

    [Fact]
    public void Extract_ThenChunk_SegmentsClausesAndSplitsLongClause()
    {
        var doc = _x.Extract(Golden("lease.pdf"));
        var parents = new ChunkExtractor(new FakeEmbedder()).Extract(doc);
        var headings = parents.Select(p => p.Heading).ToList();

        Assert.Contains("4.2", headings);
        Assert.Contains("5", headings);
        Assert.Contains("7.1", headings);

        var p42 = parents.Single(p => p.Heading == "4.2");
        Assert.Contains("terminate", p42.Text);

        // Small-to-big: the long maintenance clause (5) splits into ≥ 2 children (DoD 6).
        var clause5 = parents.Single(p => p.Heading == "5");
        var children = new SubChunker(new FakeEmbedder(), chunkSize: 64, chunkOverlap: 8).Split(clause5);
        Assert.True(children.Count >= 2, $"expected ≥2 children, got {children.Count}");
        Assert.All(children, c => Assert.True(c.TokenCount <= 64));
    }

    static string FindFixtures()
    {
        var dir = AppContext.BaseDirectory;
        while (dir != null)
        {
            var candidate = Path.Combine(dir, "tests", "fixtures");
            if (Directory.Exists(candidate)) return candidate;
            dir = Path.GetDirectoryName(dir);
        }
        throw new DirectoryNotFoundException("Cannot find tests/fixtures");
    }
}
