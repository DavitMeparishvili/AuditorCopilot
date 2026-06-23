namespace AuditorCopilot.Core.Rag;

/// <summary>
/// Surfaces indexing-status transitions to clients (§4.8/§4.9 — the status dots). Implemented in the
/// Backend over SignalR; a no-op in tests. Kept in Core so Infrastructure's <c>IndexingService</c> does
/// not depend on ASP.NET.
/// </summary>
public interface IIndexingNotifier
{
    Task IndexingStatusAsync(string fileId, string status, int? chunkCount, string? error, CancellationToken ct);
}
