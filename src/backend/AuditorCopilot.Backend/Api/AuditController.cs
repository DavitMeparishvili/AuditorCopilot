using System.Globalization;
using System.Text.Json;
using Anthropic;
using AuditorCopilot.Backend.Hubs;
using AuditorCopilot.Backend.Services;
using AuditorCopilot.Core.Agent;
using AuditorCopilot.Core.LetterGeneration;
using AuditorCopilot.Core.Models;
using AuditorCopilot.Core.Reconciliation;
using AuditorCopilot.Core.Tools;
using AuditorCopilot.Infrastructure.Audit;
using AuditorCopilot.Infrastructure.DuckDb;
using AuditorCopilot.Infrastructure.Files;
using AuditorCopilot.Infrastructure.Letters;
using AuditorCopilot.Infrastructure.Llm;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.SignalR;
using Microsoft.Extensions.Options;

namespace AuditorCopilot.Backend.Api;

[ApiController]
[Route("api/audit")]
public sealed class AuditController(
    RunLockService runLock,
    AgentRunner agentRunner,
    AuditStore auditStore,
    DuckDbConnectionFactory duckFactory,
    SelectionLoader selectionLoader,
    SqlGuard sqlGuard,
    EngagementFileInspector fileInspector,
    SourceFileRegistry sourceFiles,
    FindFuzzyMatchesTool fuzzyTool,
    GenerateConfirmationLettersTool generateLettersTool,
    IHubContext<SessionHub> hub,
    IOptions<LlmOptions> llmOptions,
    IOptions<DuckOptions> duckOptions,
    IOptions<ReconciliationOptions> reconciliationOptions,
    IOptions<LettersOptions> lettersOptions,
    IOptions<AuditorCopilot.Core.Rag.RagOptions> ragOptions,
    AuditorCopilot.Core.Rag.SuspiciousContentDetector suspiciousDetector,
    IEnumerable<AuditorCopilot.Core.Embeddings.IEmbedder> embedders,
    ILogger<AuditController> logger,
    ILogger<ExecuteLedgerQueryTool> toolLogger) : ControllerBase
{
    [HttpPost("chat")]
    public async Task<IActionResult> Chat([FromBody] ChatRequest req)
    {
        if (req.Selection == null || string.IsNullOrWhiteSpace(req.Prompt))
            return BadRequest(Error("VALIDATION", "prompt and selection are required"));

        var runId = Guid.NewGuid().ToString();

        if (!runLock.TryAcquire(runId, out var cts))
        {
            var (_, activeId) = runLock.GetState();
            return Conflict(Error("AGENT_BUSY", "Another run is active", new { active_run_id = activeId }));
        }

        // Log run_started
        var userId = Environment.UserName;
        auditStore.Append(new AuditEntry
        {
            UserId = userId,
            RunId = runId,
            EntryType = "run_started",
            ModelUsed = llmOptions.Value.ModelId,
        });

        _ = Task.Run(async () =>
        {
            // Phase 4: per-tier read index handles for this run's RAG retrieval; disposed in finally.
            var ragIndexes = new List<AuditorCopilot.Core.Rag.IDocumentIndex>();
            try
            {
                await hub.Clients.All.SendAsync(SessionHubEvents.LockChanged, new { busy = true, activeRunId = runId }, cts.Token);
                await hub.Clients.All.SendAsync(SessionHubEvents.RunStarted, new { runId }, cts.Token);

                // Create per-run DuckDB connection, load selection, and wire the tool to it.
                // ExecuteLedgerQueryTool MUST share this connection — it is the one with selected_range.
                using var conn = duckFactory.CreateRunConnection();
                var schema = selectionLoader.Load(conn, req.Selection);
                var ledgerTool = new ExecuteLedgerQueryTool(conn, sqlGuard, duckOptions, toolLogger);

                // Phase 2: when source files are registered, run the multi-file reconciliation
                // mode — v2 prompt with the registered-file summary + the fuzzy-matching tool.
                // Otherwise fall back to the Phase 1 single-cell loop (engagement CSV inspection).
                var registered = sourceFiles.List();
                string? registeredFilesSummary = null;
                IReadOnlyList<EngagementFileInfo>? availableFiles = null;
                IReadOnlyList<IToolHandler> perRunTools = [ledgerTool];

                if (registered.Count > 0)
                {
                    registeredFilesSummary = RegisteredFileSummary.Build(registered);

                    // Phase 3: include generate_confirmation_letters tool when templates are registered.
                    // Set per-run context on the (singleton) tool before the agent loop.
                    var hasTemplate = registered.Any(f =>
                        string.Equals(f.Kind, "template", StringComparison.OrdinalIgnoreCase));

                    generateLettersTool.RunId    = runId;
                    generateLettersTool.UserId   = userId;
                    generateLettersTool.ModelUsed = llmOptions.Value.ModelId;
                    generateLettersTool.Progress  = new Progress<string>(msg =>
                        _ = hub.Clients.All.SendAsync(SessionHubEvents.RunStatus,
                            new { runId, step = "letter_gen", message = msg }));

                    perRunTools = hasTemplate
                        ? (IReadOnlyList<IToolHandler>)[ledgerTool, fuzzyTool, generateLettersTool]
                        : [ledgerTool, fuzzyTool];
                }
                else
                {
                    availableFiles = fileInspector.Inspect(conn);
                }

                // Phase 4: when RAG is configured, expose search_documents over the per-tier index DBs
                // (read path, D59). The AgentRunner adds the terminal answer_question tool + selects
                // prompt v5 automatically when search_documents is present (D57/D58).
                var ragEmbedder = embedders.FirstOrDefault();
                if (ragOptions.Value.Enabled && ragEmbedder is not null)
                {
                    var rag = ragOptions.Value;
                    if (!string.IsNullOrWhiteSpace(rag.EngagementIndexPath))
                        ragIndexes.Add(new AuditorCopilot.Infrastructure.Rag.SqliteVecIndex(rag.EngagementIndexPath, "engagement"));
                    if (!string.IsNullOrWhiteSpace(rag.GlobalLibraryRoot) && !string.IsNullOrWhiteSpace(rag.GlobalIndexPath))
                        ragIndexes.Add(new AuditorCopilot.Infrastructure.Rag.SqliteVecIndex(rag.GlobalIndexPath, "global"));

                    var retriever = new AuditorCopilot.Core.Rag.HybridRetriever(ragEmbedder, ragIndexes, ragOptions);
                    var searchTool = new AuditorCopilot.Core.Rag.SearchDocumentsTool(retriever, suspiciousDetector);
                    perRunTools = perRunTools.Append(searchTool).ToList();
                }

                var materialityThreshold = reconciliationOptions.Value.MaterialityThreshold.HasValue
                    ? reconciliationOptions.Value.MaterialityThreshold.Value.ToString("F2")
                    : null;

                // Merge fields not present in the aging file are injected into the v3 prompt
                // (the model has no other source for them). LetterDate/ConfirmationDeadline are
                // computed server-side from today so generation is deterministic.
                var today = DateTime.Today;
                var letterDate = today.ToString("MMMM d, yyyy", CultureInfo.InvariantCulture);
                var confirmationDeadline = today
                    .AddDays(lettersOptions.Value.ConfirmationDeadlineDays)
                    .ToString("MMMM d, yyyy", CultureInfo.InvariantCulture);
                var auditFirmName = lettersOptions.Value.AuditFirmName;
                var balanceAsOfDate = lettersOptions.Value.BalanceAsOfDate;
                var confirmationReplyEmail = lettersOptions.Value.ConfirmationReplyEmail;

                // Multi-turn (Option A): the add-in supplies prior turns so the agent can resume an
                // exchange. Keep only well-formed user/assistant text turns; cap length to bound the
                // prompt size and ignore any client-supplied tool-call noise.
                var conversationHistory = (req.History ?? [])
                    .Where(t => (t.Role == "user" || t.Role == "assistant") && !string.IsNullOrWhiteSpace(t.Content))
                    .TakeLast(40)
                    .Select(t => new LlmMessage(t.Role, t.Content))
                    .ToList();

                var result = await agentRunner.RunAsync(
                    runId,
                    req.Prompt,
                    schema,
                    llmOptions.Value.ModelId,
                    onStatus: async (step, msg, ct) =>
                        await hub.Clients.All.SendAsync(SessionHubEvents.RunStatus,
                            new { runId, step, message = msg }, ct),
                    onToken: async (delta, ct) =>
                        await hub.Clients.All.SendAsync(SessionHubEvents.TokenStream,
                            new { runId, delta }, ct),
                    cts.Token,
                    perRunTools: perRunTools,
                    availableFiles: availableFiles,
                    registeredFilesSummary: registeredFilesSummary,
                    materialityThreshold: materialityThreshold,
                    auditFirmName: auditFirmName,
                    confirmationDeadline: confirmationDeadline,
                    letterDate: letterDate,
                    balanceAsOfDate: balanceAsOfDate,
                    confirmationReplyEmail: confirmationReplyEmail,
                    conversationHistory: conversationHistory);

                // Log terminal
                auditStore.Append(new AuditEntry
                {
                    UserId = userId,
                    RunId = runId,
                    EntryType = "run_terminal",
                    Status = result.Status.ToString(),
                    SystemPromptHash = result.SystemPromptHash,
                    ToolCallsJson = JsonSerializer.Serialize(result.Trace.Take(50)), // truncated
                    PromptTokens = result.TotalUsage.PromptTokens,
                    CompletionTokens = result.TotalUsage.CompletionTokens,
                    EstCostUsd = result.TotalUsage.EstimatedCostUsd.ToString("F6"),
                    ModelUsed = llmOptions.Value.ModelId,
                });

                if (result.Status == RunStatus.ProposalsReady && result.Proposals != null)
                {
                    foreach (var p in result.Proposals)
                    {
                        auditStore.Append(new AuditEntry
                        {
                            UserId = userId,
                            RunId = runId,
                            EntryType = "proposal_emitted",
                            ProposalId = p.ProposalId,
                            Action = p.Action,
                            TargetJson = JsonSerializer.Serialize(p.Target),
                            OldValue = p.OldValue,
                            NewValue = p.NewValue,
                            Reasoning = p.Reasoning,
                            CitationsJson = JsonSerializer.Serialize(p.Citations),
                            ModelUsed = llmOptions.Value.ModelId,
                        });
                    }

                    await hub.Clients.All.SendAsync(SessionHubEvents.ProposalsReady,
                        new { runId, proposals = result.Proposals }, cts.Token);
                    await hub.Clients.All.SendAsync(SessionHubEvents.RunCompleted,
                        new { runId, terminalState = result.Status.ToString(), usage = result.TotalUsage }, cts.Token);
                }
                else if (result.Status == RunStatus.DocumentsGenerated && result.GeneratedDocuments != null)
                {
                    var docs = result.GeneratedDocuments;
                    await hub.Clients.All.SendAsync(SessionHubEvents.DocumentsGenerated,
                        new
                        {
                            runId,
                            generatedCount  = docs.GeneratedCount,
                            skippedCount    = docs.SkippedCount,
                            outputFolder    = docs.OutputFolder,
                            documents       = docs.Documents.Select(d => new
                            {
                                docId       = d.DocId,
                                accountName = d.AccountName,
                                balance     = d.Balance,
                                outputPath  = d.OutputPath,
                            }),
                            skipped = docs.Skipped.Select(s => new
                            {
                                accountName = s.AccountName,
                                reason      = s.Reason,
                            }),
                        }, cts.Token);
                    await hub.Clients.All.SendAsync(SessionHubEvents.RunCompleted,
                        new { runId, terminalState = result.Status.ToString(), usage = result.TotalUsage }, cts.Token);
                }
                else if (result.Status == RunStatus.AnswerReady && result.Answer != null)
                {
                    var ans = result.Answer;
                    // Immutable answer entry in the hash chain (§4.5/§10).
                    auditStore.Append(new AuditEntry
                    {
                        UserId = userId,
                        RunId = runId,
                        EntryType = "answer",
                        Action = "answer_question",
                        Reasoning = ans.AnswerText,
                        CitationsJson = JsonSerializer.Serialize(ans.Citations),
                        Status = "AnswerReady",
                        ModelUsed = llmOptions.Value.ModelId,
                    });

                    await hub.Clients.All.SendAsync(SessionHubEvents.AnswerReady, new
                    {
                        runId,
                        answerText = ans.AnswerText,
                        anySuspicious = ans.AnySuspicious,
                        citations = ans.Citations.Select(c => new
                        {
                            chunkId = c.ChunkId,
                            file = c.File,
                            page = c.Page,
                            tier = c.Tier,
                            heading = c.Heading,
                            snippet = c.Snippet,
                            suspicious = c.Suspicious,
                        }),
                    }, cts.Token);
                    await hub.Clients.All.SendAsync(SessionHubEvents.RunCompleted,
                        new { runId, terminalState = result.Status.ToString(), usage = result.TotalUsage }, cts.Token);
                }
                else if (result.Status == RunStatus.FailedLlmUnreachable)
                {
                    await hub.Clients.All.SendAsync(SessionHubEvents.RunFailed,
                        new { runId, code = "LLM_UNREACHABLE", message = result.Message }, cts.Token);
                }
                else
                {
                    await hub.Clients.All.SendAsync(SessionHubEvents.RunCompleted,
                        new { runId, terminalState = result.Status.ToString(), message = result.Message, usage = result.TotalUsage }, cts.Token);
                }
            }
            catch (OperationCanceledException)
            {
                await hub.Clients.All.SendAsync(SessionHubEvents.RunCompleted,
                    new { runId, terminalState = "Cancelled" });
            }
            catch (Exception ex)
            {
                logger.LogError(ex, "Run {RunId} failed with unexpected exception", runId);
                await hub.Clients.All.SendAsync(SessionHubEvents.RunFailed,
                    new { runId, code = "INTERNAL", message = "Internal error" });
            }
            finally
            {
                foreach (var idx in ragIndexes) (idx as IDisposable)?.Dispose();
                runLock.Release(runId);
                await hub.Clients.All.SendAsync(SessionHubEvents.LockChanged, new { busy = false, activeRunId = (string?)null });
            }
        }, CancellationToken.None);

        return Accepted(new { run_id = runId });
    }

    [HttpPost("commit")]
    public IActionResult Commit([FromBody] CommitRequest req)
    {
        if (string.IsNullOrWhiteSpace(req.ProposalId) || string.IsNullOrWhiteSpace(req.Decision))
            return BadRequest(Error("VALIDATION", "proposal_id and decision are required"));

        if (req.Decision == "approved" && string.IsNullOrWhiteSpace(req.WrittenValue))
            return BadRequest(Error("VALIDATION", "written_value is required when decision is 'approved'"));

        var entry = auditStore.Append(new AuditEntry
        {
            UserId = Environment.UserName,
            RunId = req.RunId ?? "",
            EntryType = "decision",
            ProposalId = req.ProposalId,
            Status = req.Decision,
            NewValue = req.WrittenValue,
        });

        return Ok(new { logged = true, seq = entry.Seq });
    }

    [HttpPost("runs/{runId}/cancel")]
    public IActionResult Cancel(string runId)
    {
        if (!runLock.TryCancel(runId))
            return NotFound(Error("NOT_FOUND", "No active run with that id"));
        return Accepted();
    }

    static object Error(string code, string message, object? extra = null) =>
        new { error = new { code, message } };
}

public sealed class ChatRequest
{
    public string Prompt { get; set; } = "";
    public SelectionData? Selection { get; set; }

    /// <summary>
    /// Prior conversation turns (oldest first), supplied by the add-in so the agent can continue
    /// a multi-turn exchange (e.g. answer a clarifying question it asked on a previous send).
    /// The server is otherwise stateless; this is the only conversation context it receives.
    /// </summary>
    public List<ChatTurn>? History { get; set; }
}

/// <summary>One prior conversation turn. <see cref="Role"/> is "user" or "assistant".</summary>
public sealed class ChatTurn
{
    public string Role { get; set; } = "";
    public string Content { get; set; } = "";
}

public sealed class CommitRequest
{
    public string? RunId { get; set; }
    public string ProposalId { get; set; } = "";
    public string Decision { get; set; } = "";
    public string? WrittenValue { get; set; }
}
