using System.Text;
using System.Text.RegularExpressions;
using AuditorCopilot.Core.Embeddings;

namespace AuditorCopilot.Core.Rag;

/// <summary>
/// Segments an <see cref="ExtractedDocument"/> into <b>parent</b> chunks at semantic boundaries
/// (§4.3): clause numbers (<c>4.2</c>, <c>4.2(b)</c>), "Section N"/"Article N", and short ALL-CAPS
/// headings. Falls back to paragraph blocks (blank-line separated) when no structure is detected.
/// Deterministic for a fixed document; boundaries are pinned by <c>expected_chunks.json</c>.
/// </summary>
public sealed class ChunkExtractor(ITokenizer tokenizer)
{
    // A line starting with a clause number: "4", "4.2", "4.2(b)" followed by whitespace + text.
    static readonly Regex ClauseNumber = new(@"^\s*(\d+(?:\.\d+)*(?:\([a-z]\))?)\s+\S", RegexOptions.Compiled);
    // "Section 3", "Article IV", "ARTICLE 5".
    static readonly Regex SectionHeading = new(@"^\s*((?:Section|Article)\s+[\w\.]+)\b", RegexOptions.Compiled | RegexOptions.IgnoreCase);

    public IReadOnlyList<Chunk> Extract(ExtractedDocument doc)
    {
        var lines = Flatten(doc);
        var hasStructure = lines.Any(l => DetectHeading(l.Text) is not null);

        return hasStructure ? SegmentByHeading(lines, doc) : SegmentByParagraph(lines, doc);
    }

    // ── Heading-driven segmentation ──────────────────────────────────────────────────

    List<Chunk> SegmentByHeading(List<DocLine> lines, ExtractedDocument doc)
    {
        var parents = new List<Chunk>();
        var buffer = new List<DocLine>();
        string? heading = null;
        var ordinal = 0;

        void Flush()
        {
            if (buffer.Count == 0) return;
            parents.Add(BuildParent(buffer, heading, ordinal++, doc));
            buffer.Clear();
        }

        foreach (var line in lines)
        {
            var h = DetectHeading(line.Text);
            if (h is not null)
            {
                Flush();          // close the previous parent at the new boundary
                heading = h;
            }
            buffer.Add(line);
        }
        Flush();
        return parents;
    }

    // ── Paragraph fallback (no headings detected) ─────────────────────────────────────

    List<Chunk> SegmentByParagraph(List<DocLine> lines, ExtractedDocument doc)
    {
        var parents = new List<Chunk>();
        var buffer = new List<DocLine>();
        var ordinal = 0;

        void Flush()
        {
            if (buffer.Count == 0) return;
            parents.Add(BuildParent(buffer, null, ordinal++, doc));
            buffer.Clear();
        }

        foreach (var line in lines)
        {
            if (string.IsNullOrWhiteSpace(line.Text)) { Flush(); continue; }
            buffer.Add(line);
        }
        Flush();
        return parents;
    }

    Chunk BuildParent(List<DocLine> buffer, string? heading, int ordinal, ExtractedDocument doc)
    {
        var text = string.Join("\n", buffer.Select(l => l.Text)).Trim();
        var pageStart = buffer.Min(l => l.Page);
        var pageEnd = buffer.Max(l => l.Page);
        var bbox = MergeBbox(doc, pageStart, pageEnd);
        return new Chunk(
            ChunkId: Guid.NewGuid().ToString(),
            ParentId: null,
            Level: ChunkLevel.Parent,
            Ordinal: ordinal,
            PageStart: pageStart,
            PageEnd: pageEnd,
            Bbox: bbox,
            Heading: heading,
            Text: text,
            TokenCount: tokenizer.CountTokens(text));
    }

    /// <summary>Returns the heading token if the line begins a new parent, else null.</summary>
    public static string? DetectHeading(string line)
    {
        if (string.IsNullOrWhiteSpace(line)) return null;

        var clause = ClauseNumber.Match(line);
        if (clause.Success) return clause.Groups[1].Value;

        var section = SectionHeading.Match(line);
        if (section.Success) return section.Groups[1].Value.Trim();

        if (IsAllCapsHeading(line)) return line.Trim();
        return null;
    }

    static bool IsAllCapsHeading(string line)
    {
        var t = line.Trim();
        if (t.Length is < 2 or > 60) return false;
        if (t.Split(' ', StringSplitOptions.RemoveEmptyEntries).Length > 8) return false;
        var letters = t.Where(char.IsLetter).ToArray();
        if (letters.Length < 2) return false;
        return letters.All(char.IsUpper);
    }

    // ── Helpers ────────────────────────────────────────────────────────────────────

    static List<DocLine> Flatten(ExtractedDocument doc)
    {
        var lines = new List<DocLine>();
        foreach (var page in doc.Pages)
        {
            var pageLines = page.Text.Replace("\r\n", "\n").Split('\n');
            foreach (var l in pageLines)
                lines.Add(new DocLine(page.PageNumber, l));
        }
        return lines;
    }

    /// <summary>Best-effort highlight box: union of all word boxes on the parent's pages (§9 — full
    /// table/word-precise grouping is a noted limitation). Null when no words are available.</summary>
    static double[]? MergeBbox(ExtractedDocument doc, int pageStart, int pageEnd)
    {
        double x0 = double.MaxValue, y0 = double.MaxValue, x1 = double.MinValue, y1 = double.MinValue;
        var any = false;
        foreach (var page in doc.Pages)
        {
            if (page.PageNumber < pageStart || page.PageNumber > pageEnd) continue;
            foreach (var w in page.Words)
            {
                any = true;
                x0 = Math.Min(x0, w.X0); y0 = Math.Min(y0, w.Y0);
                x1 = Math.Max(x1, w.X1); y1 = Math.Max(y1, w.Y1);
            }
        }
        return any ? [x0, y0, x1, y1] : null;
    }

    readonly record struct DocLine(int Page, string Text);
}
