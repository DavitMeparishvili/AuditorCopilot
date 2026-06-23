namespace AuditorCopilot.Core.Rag;

/// <summary>A parsed PDF: per-page text + words, page count, detected language, text-layer flag.</summary>
public sealed record ExtractedDocument(
    IReadOnlyList<ExtractedPage> Pages,
    int PageCount,
    string Language,
    bool HasTextLayer);

/// <summary>One page: its concatenated text and the word boxes that compose it.</summary>
public sealed record ExtractedPage(
    int PageNumber,
    string Text,
    IReadOnlyList<ExtractedWord> Words);

/// <summary>
/// A word with its bounding box in PDF user space (origin bottom-left). Bbox = [x0,y0,x1,y1];
/// used to compute a citation highlight region for a chunk (§4.2).
/// </summary>
public sealed record ExtractedWord(string Text, double X0, double Y0, double X1, double Y1);
