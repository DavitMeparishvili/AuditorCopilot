using AuditorCopilot.Core.Rag;
using UglyToad.PdfPig;
using UglyToad.PdfPig.Content;

namespace AuditorCopilot.Infrastructure.Rag;

/// <summary>
/// Local PDF extractor (D51) over UglyToad.PdfPig (MIT, pure-managed, cross-platform — no native dep,
/// no cloud). Produces per-page text plus word-level bounding boxes; words are grouped into lines by
/// vertical proximity so clause/heading structure survives for the chunker. Best-effort table grouping
/// only — full table-structure extraction is a noted limitation (§9), with cloud DI as the configurable
/// upgrade behind this same interface (§1.3).
/// </summary>
public sealed class PdfPigExtractor : IPdfExtractor
{
    // Words whose baselines are within this many points are treated as the same line.
    const double LineTolerance = 3.0;

    static readonly string[] EnglishStopwords =
        ["the", "and", "of", "to", "in", "for", "this", "that", "shall", "is", "or", "a"];

    public PdfProbe Probe(string path)
    {
        using var doc = PdfDocument.Open(path);
        var pageCount = doc.NumberOfPages;
        var hasText = false;
        var sample = new System.Text.StringBuilder();
        foreach (var page in doc.GetPages())
        {
            var words = page.GetWords().ToList();
            if (words.Count > 0)
            {
                hasText = true;
                if (sample.Length < 4000)
                    sample.Append(' ').Append(string.Join(' ', words.Take(200).Select(w => w.Text)));
            }
        }
        return new PdfProbe(pageCount, GuessLanguage(sample.ToString()), hasText);
    }

    public ExtractedDocument Extract(string path)
    {
        using var doc = PdfDocument.Open(path);
        var pages = new List<ExtractedPage>(doc.NumberOfPages);
        var anyText = false;
        var langSample = new System.Text.StringBuilder();

        foreach (var page in doc.GetPages())
        {
            var words = page.GetWords().ToList();
            if (words.Count > 0) anyText = true;

            var extractedWords = words.Select(w => new ExtractedWord(
                w.Text,
                w.BoundingBox.Left, w.BoundingBox.Bottom, w.BoundingBox.Right, w.BoundingBox.Top)).ToList();

            var text = BuildPageText(words);
            if (langSample.Length < 4000) langSample.Append(' ').Append(text);
            pages.Add(new ExtractedPage(page.Number, text, extractedWords));
        }

        return new ExtractedDocument(pages, doc.NumberOfPages, GuessLanguage(langSample.ToString()), anyText);
    }

    /// <summary>Groups words into lines by baseline proximity, ordered top→bottom then left→right, so
    /// the chunker sees clause/heading structure (one heading per line).</summary>
    static string BuildPageText(IReadOnlyList<Word> words)
    {
        if (words.Count == 0) return "";

        var lines = new List<(double Baseline, List<Word> Words)>();
        foreach (var w in words.OrderByDescending(w => w.BoundingBox.Bottom))
        {
            var line = lines.FirstOrDefault(l => Math.Abs(l.Baseline - w.BoundingBox.Bottom) <= LineTolerance);
            if (line.Words is null)
            {
                line = (w.BoundingBox.Bottom, new List<Word>());
                lines.Add(line);
            }
            line.Words.Add(w);
        }

        var sb = new System.Text.StringBuilder();
        foreach (var line in lines.OrderByDescending(l => l.Baseline))
        {
            var ordered = line.Words.OrderBy(w => w.BoundingBox.Left).Select(w => w.Text);
            sb.AppendLine(string.Join(' ', ordered));
        }
        return sb.ToString().TrimEnd();
    }

    /// <summary>Cheap language guess (§4.2): English stopword density → "en", else "und". Non-"en" is
    /// stored + warned; the embedder is English-only (§1.3).</summary>
    static string GuessLanguage(string sample)
    {
        if (string.IsNullOrWhiteSpace(sample)) return "und";
        var tokens = sample.ToLowerInvariant()
            .Split([' ', '\n', '\r', '\t', '.', ',', ';', ':', '(', ')'], StringSplitOptions.RemoveEmptyEntries);
        if (tokens.Length == 0) return "und";
        var hits = tokens.Count(t => EnglishStopwords.Contains(t));
        return (double)hits / tokens.Length >= 0.03 ? "en" : "und";
    }
}
