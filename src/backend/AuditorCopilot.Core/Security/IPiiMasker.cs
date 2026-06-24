namespace AuditorCopilot.Core.Security;

/// <summary>
/// Optional pre-egress PII masking seam (D68, §8.1). Applied at the single <c>search_documents</c>
/// egress choke-point on document-derived text only — never numeric SQL/DuckDB results. Masking
/// affects only what is sent to the LLM; the stored chunk and the on-screen citation stay unmasked.
/// Off by default (the no-op masker is injected when disabled).
/// </summary>
public interface IPiiMasker
{
    /// <summary>Returns <paramref name="text"/> with detected PII replaced by typed placeholders.</summary>
    string Mask(string text);
}

/// <summary>Pass-through masker used when PII masking is disabled (§4.5).</summary>
public sealed class NoOpPiiMasker : IPiiMasker
{
    public string Mask(string text) => text;
}
