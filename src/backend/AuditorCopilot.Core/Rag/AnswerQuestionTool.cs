using System.Text.Json;
using AuditorCopilot.Core.Models;

namespace AuditorCopilot.Core.Rag;

/// <summary>A verified citation on a cited answer (fills the Phase 1 reserved <c>kind:"document"</c>, §4.7).
/// file/page/tier/heading/snippet/suspicious are re-derived from the retrieval trace — never trusted
/// from the model (§4.5 step 3).</summary>
public sealed record AnswerCitation(
    string Kind,
    string ChunkId,
    string File,
    string FullPath,
    int Page,
    double[]? Bbox,
    string Tier,
    string? Heading,
    string Snippet,
    bool Suspicious)
{
    public const string DocumentKind = "document";
}

/// <summary>The validated terminal answer (D57): answer text + ≥1 back-verified citation.</summary>
public sealed record AnswerResult(string AnswerText, IReadOnlyList<AnswerCitation> Citations)
{
    public bool AnySuspicious => Citations.Any(c => c.Suspicious);
}

/// <summary>
/// The <c>answer_question</c> terminal tool (D57). Its definition is appended to the LLM tool list
/// whenever the RAG tools are registered (mirroring <c>emit_proposals</c>). Validation is pure and
/// back-verifies every citation against the chunk_ids a <c>search_documents</c> call returned earlier
/// in this run's trace (§4.5, §8.2 M3, §8.3 L2). The model's asserted provenance is discarded and the
/// trusted index values are substituted.
/// </summary>
public static class AnswerQuestionTool
{
    public const string Name = "answer_question";

    public static readonly ToolDefinition Definition = new(
        Name,
        "Submit a final, cited answer to the user's question. Every factual claim must be backed by " +
        "at least one passage returned by search_documents in THIS run. Calling this ends the run. " +
        "If you cannot cite a retrieved passage, do NOT call this — reply in plain text instead.",
        """
        {
          "type": "object",
          "properties": {
            "answer_text": { "type": "string", "description": "The answer, grounded only in cited passages." },
            "citations": {
              "type": "array",
              "description": "At least one citation; each chunk_id must be one search_documents returned this run.",
              "items": {
                "type": "object",
                "properties": {
                  "chunk_id": { "type": "string", "description": "The chunk_id of a retrieved passage." },
                  "file":     { "type": "string", "description": "Source file name (will be re-derived server-side)." },
                  "page":     { "type": "integer", "description": "Page number (will be re-derived server-side)." },
                  "tier":     { "type": "string", "description": "engagement | global (will be re-derived server-side)." }
                },
                "required": ["chunk_id"]
              }
            }
          },
          "required": ["answer_text", "citations"]
        }
        """);

    public sealed record ValidationOutcome(AnswerResult? Result, IReadOnlyList<string> Errors);

    /// <summary>
    /// Validates an <c>answer_question</c> tool call against the run trace. Returns the verified
    /// <see cref="AnswerResult"/> on success, otherwise a non-empty error list (→ R4 re-prompt).
    /// </summary>
    public static ValidationOutcome Validate(string argumentsJson, IReadOnlyList<ToolCallTrace> runTrace)
    {
        var errors = new List<string>();

        JsonElement root;
        try { root = JsonDocument.Parse(argumentsJson).RootElement; }
        catch { return new ValidationOutcome(null, ["answer_question arguments were not valid JSON"]); }

        var answerText = root.TryGetProperty("answer_text", out var atEl) ? atEl.GetString() ?? "" : "";
        if (string.IsNullOrWhiteSpace(answerText))
            errors.Add("answer_text is required and must be non-empty");

        // Build the trusted provenance map from chunk_ids search_documents returned this run.
        var retrieved = CollectRetrievedChunks(runTrace);

        if (!root.TryGetProperty("citations", out var citsEl) || citsEl.ValueKind != JsonValueKind.Array
            || citsEl.GetArrayLength() == 0)
        {
            errors.Add("at least one citation is required (citation-or-refuse); to refuse, reply in plain text instead");
            return new ValidationOutcome(null, errors);
        }

        var citations = new List<AnswerCitation>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var c in citsEl.EnumerateArray())
        {
            var chunkId = c.TryGetProperty("chunk_id", out var idEl) ? idEl.GetString() ?? "" : "";
            if (string.IsNullOrWhiteSpace(chunkId))
            {
                errors.Add("a citation is missing chunk_id");
                continue;
            }
            if (!retrieved.TryGetValue(chunkId, out var prov))
            {
                errors.Add($"citation chunk_id '{chunkId}' was not returned by search_documents in this run — " +
                           "you may only cite retrieved passages");
                continue;
            }
            if (!seen.Add(chunkId)) continue; // de-dupe repeated citations

            // Re-derive trusted provenance; the model does not get to assert file/page/tier (§4.5 step 3).
            citations.Add(prov);
        }

        if (errors.Count > 0)
            return new ValidationOutcome(null, errors);

        return new ValidationOutcome(new AnswerResult(answerText, citations), errors);
    }

    /// <summary>Scans the trace for <c>search_documents</c> results and maps chunk_id → trusted citation.</summary>
    static Dictionary<string, AnswerCitation> CollectRetrievedChunks(IReadOnlyList<ToolCallTrace> runTrace)
    {
        var map = new Dictionary<string, AnswerCitation>(StringComparer.Ordinal);
        foreach (var t in runTrace)
        {
            if (!string.Equals(t.ToolName, "search_documents", StringComparison.OrdinalIgnoreCase)) continue;
            JsonElement res;
            try { res = JsonDocument.Parse(t.ResultJson).RootElement; }
            catch { continue; }
            if (!res.TryGetProperty("chunks", out var chunksEl) || chunksEl.ValueKind != JsonValueKind.Array) continue;

            foreach (var ch in chunksEl.EnumerateArray())
            {
                var id = ch.TryGetProperty("chunk_id", out var e) ? e.GetString() ?? "" : "";
                if (string.IsNullOrEmpty(id)) continue;
                map[id] = new AnswerCitation(
                    Kind: AnswerCitation.DocumentKind,
                    ChunkId: id,
                    File: Str(ch, "file"),
                    FullPath: Str(ch, "full_path"),
                    Page: Int(ch, "page_start"),
                    Bbox: Bbox(ch),
                    Tier: Str(ch, "tier"),
                    Heading: ch.TryGetProperty("heading", out var hEl) && hEl.ValueKind == JsonValueKind.String
                        ? hEl.GetString() : null,
                    Snippet: Str(ch, "snippet"),
                    Suspicious: ch.TryGetProperty("suspicious", out var sEl) && sEl.ValueKind == JsonValueKind.True);
            }
        }
        return map;
    }

    static string Str(JsonElement el, string name) =>
        el.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() ?? "" : "";

    static int Int(JsonElement el, string name) =>
        el.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number ? v.GetInt32() : 0;

    static double[]? Bbox(JsonElement el)
    {
        if (!el.TryGetProperty("bbox", out var b) || b.ValueKind != JsonValueKind.Array) return null;
        var arr = b.EnumerateArray().Where(x => x.ValueKind == JsonValueKind.Number).Select(x => x.GetDouble()).ToArray();
        return arr.Length == 4 ? arr : null;
    }
}
