using Microsoft.AspNetCore.SignalR;

namespace AuditorCopilot.Backend.Hubs;

public sealed class SessionHub : Hub
{
    public override Task OnConnectedAsync() => base.OnConnectedAsync();
}

public static class SessionHubEvents
{
    public const string RunStarted = "runStarted";
    public const string RunStatus = "runStatus";
    public const string TokenStream = "tokenStream";
    public const string ProposalsReady = "proposalsReady";
    public const string RunCompleted = "runCompleted";
    public const string RunFailed = "runFailed";
    public const string LockChanged = "lockChanged";

    // Phase 2 (§4.8)
    public const string FileRegistered = "fileRegistered";
    public const string FileRemoved = "fileRemoved";
    public const string TieoutCompleted = "tieoutCompleted";

    // Phase 3 (§4.6)
    public const string DocumentsGenerated = "documentsGenerated";

    // Phase 4 (§4.9)
    public const string IndexingStatus = "indexingStatus";
    public const string AnswerReady = "answerReady";

    // Phase 5 (§4.10)
    public const string LlmStatus = "llmStatus";     // { online } on a probe transition (D6A)
    public const string QueueStatus = "queueStatus"; // { runId, position } on enqueue/drain (D69)

    // Phase 6 (§4.6) — runtime active-engagement switch (D7A). Both surfaces refresh files/skills.
    public const string EngagementChanged = "engagementChanged"; // { rootPath }
}
