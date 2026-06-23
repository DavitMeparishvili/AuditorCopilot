namespace AuditorCopilot.Core.Rag;

/// <summary>
/// Local PDF parser (D51). Implemented in Infrastructure by <c>PdfPigExtractor</c>
/// (UglyToad.PdfPig — pure-managed, cross-platform, no cloud). A cloud Document-Intelligence
/// impl of this same interface can be added later without touching Core (§1.3, §14 Q3).
/// </summary>
public interface IPdfExtractor
{
    /// <summary>
    /// Cheap metadata probe used at registration time (§4.1): page count, a coarse language guess,
    /// and whether the PDF has an extractable text layer (image-only/scanned → false → not indexable).
    /// </summary>
    PdfProbe Probe(string path);

    /// <summary>
    /// Full extraction: per-page text plus word-level bounding boxes (so a citation can carry a bbox).
    /// </summary>
    ExtractedDocument Extract(string path);
}

/// <summary>Result of <see cref="IPdfExtractor.Probe"/>: stored as <c>schema_json</c> metadata.</summary>
public sealed record PdfProbe(int PageCount, string Language, bool HasTextLayer);
