using AuditorCopilot.Core.Engagements;
using AuditorCopilot.Core.Rag;
using Microsoft.Extensions.Options;

namespace AuditorCopilot.Backend.Services;

/// <summary>
/// Phase 6 (§4.6, D7A). Re-points the per-engagement RAG index sidecar on an engagement switch by
/// swapping <see cref="RagOptions.EngagementIndexPath"/> to <c>{root}/.audit_index.db</c>. The
/// <see cref="RagOptions.GlobalIndexPath"/> is never touched (the global tier persists). This swaps the
/// path the retriever opens on its next read; it does <b>not</b> re-embed existing documents
/// (§4.6 "no re-index on switch").
/// </summary>
public sealed class RagIndexRepointer(IOptions<RagOptions> rag) : IEngagementScopedResource
{
    readonly RagOptions _rag = rag.Value;

    public void Repoint(string engagementRoot)
    {
        if (!string.IsNullOrWhiteSpace(engagementRoot))
            _rag.EngagementIndexPath = Path.Combine(engagementRoot, ".audit_index.db");
    }
}
