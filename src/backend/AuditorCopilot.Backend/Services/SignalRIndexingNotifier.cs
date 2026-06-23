using AuditorCopilot.Backend.Hubs;
using AuditorCopilot.Core.Rag;
using Microsoft.AspNetCore.SignalR;

namespace AuditorCopilot.Backend.Services;

/// <summary>
/// Broadcasts <c>indexingStatus</c> to all clients as the background <c>IndexingService</c> transitions
/// each <c>embedding_jobs</c> row (§4.9). The Backend-side impl of the Core <see cref="IIndexingNotifier"/>
/// seam, keeping Infrastructure free of SignalR.
/// </summary>
public sealed class SignalRIndexingNotifier(IHubContext<SessionHub> hub) : IIndexingNotifier
{
    public Task IndexingStatusAsync(string fileId, string status, int? chunkCount, string? error, CancellationToken ct) =>
        hub.Clients.All.SendAsync(SessionHubEvents.IndexingStatus,
            new { fileId, status, chunkCount, error }, ct);
}
