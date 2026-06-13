using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using AuditorCopilot.Core.Models;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace AuditorCopilot.Core.Agent;

public delegate Task RunStatusCallback(string step, string message, CancellationToken ct);
public delegate Task TokenStreamCallback(string delta, CancellationToken ct);

public sealed class AgentRunner(
    ILlmGateway gateway,
    IEnumerable<IToolHandler> tools,
    IProposalValidator proposalValidator,
    IOptions<AgentOptions> options,
    ILogger<AgentRunner> logger)
{
    static readonly string SystemPromptText = LoadSystemPrompt();
    static readonly string SystemPromptHash = ComputeHash(SystemPromptText);

    readonly AgentOptions _options = options.Value;
    readonly IReadOnlyDictionary<string, IToolHandler> _tools =
        tools.ToDictionary(t => t.ToolName, StringComparer.OrdinalIgnoreCase);

    public async Task<RunResult> RunAsync(
        string runId,
        string userPrompt,
        SelectionSchema selectionSchema,
        string modelId,
        RunStatusCallback? onStatus,
        TokenStreamCallback? onToken,
        CancellationToken ct)
    {
        var messages = new List<LlmMessage>
        {
            new("user", BuildUserMessage(userPrompt, selectionSchema))
        };

        var trace = new List<ToolCallTrace>();
        var totalUsage = TokenUsage.Zero;
        var repeatTracker = new Dictionary<string, int>(StringComparer.Ordinal);
        var consecutiveToolFailures = 0;
        var repromptCount = 0;

        for (var iteration = 0; iteration < _options.MaxIterations; iteration++)
        {
            ct.ThrowIfCancellationRequested();

            LlmTurnResult turn;
            try
            {
                turn = await gateway.CompleteAsync(
                    new LlmRequest(SystemPromptText, messages, GetToolDefinitions(), modelId), ct);
            }
            catch (LlmUnreachableException ex)
            {
                logger.LogError(ex, "LLM unreachable on run {RunId}", runId);
                return new RunResult(runId, RunStatus.FailedLlmUnreachable, null,
                    ex.Message, totalUsage, trace, SystemPromptHash);
            }

            totalUsage += turn.Usage;

            if (turn.ToolCalls.Count == 0)
            {
                // Pure text response — informational, no proposals
                if (onToken != null && turn.Text is { Length: > 0 })
                    await onToken(turn.Text, ct);
                return new RunResult(runId, RunStatus.CompletedWithMessage, null,
                    turn.Text, totalUsage, trace, SystemPromptHash);
            }

            // Process tool calls
            var toolResultMessages = new List<string>();
            foreach (var call in turn.ToolCalls)
            {
                ct.ThrowIfCancellationRequested();

                // R2 repeat detection
                var repeatKey = $"{call.ToolName}::{CanonicalJson(call.ArgumentsJson)}";
                repeatTracker.TryGetValue(repeatKey, out var count);
                repeatTracker[repeatKey] = count + 1;
                if (repeatTracker[repeatKey] >= _options.RepeatThreshold)
                {
                    logger.LogWarning("Run {RunId}: repeat detected for {Tool}", runId, call.ToolName);
                    return new RunResult(runId, RunStatus.HaltedLoopDetected, null,
                        $"Repeated call to {call.ToolName} detected.", totalUsage, trace, SystemPromptHash);
                }

                if (call.ToolName.Equals("emit_proposals", StringComparison.OrdinalIgnoreCase))
                {
                    // R4 re-prompt logic
                    var (proposals, errors) = proposalValidator.Validate(
                        runId, call.ArgumentsJson, selectionSchema, trace);

                    if (errors.Count > 0)
                    {
                        if (repromptCount >= _options.RepromptCap)
                        {
                            return new RunResult(runId, RunStatus.HaltedMalformedOutput, null,
                                "Proposal validation failed after max re-prompts.", totalUsage, trace, SystemPromptHash);
                        }
                        repromptCount++;
                        var errorMsg = JsonSerializer.Serialize(errors);
                        messages.Add(new("assistant", JsonSerializer.Serialize(turn.ToolCalls)));
                        messages.Add(new("user", $"Your proposals had validation errors. Fix them and retry emit_proposals:\n{errorMsg}"));
                        if (onStatus != null)
                            await onStatus($"step_{iteration}", $"Proposal validation failed, re-prompting ({repromptCount}/{_options.RepromptCap})...", ct);
                        goto continueLoop;
                    }

                    return new RunResult(runId, RunStatus.ProposalsReady, proposals, null,
                        totalUsage, trace, SystemPromptHash);
                }

                // R3 per-tool timeout handled by tool itself; wrap with outer timeout
                if (!_tools.TryGetValue(call.ToolName, out var handler))
                {
                    toolResultMessages.Add($"Unknown tool: {call.ToolName}");
                    consecutiveToolFailures++;
                }
                else
                {
                    var sw = System.Diagnostics.Stopwatch.StartNew();
                    try
                    {
                        using var toolCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                        toolCts.CancelAfter(TimeSpan.FromSeconds(35)); // R3 outer timeout
                        var result = await handler.ExecuteAsync(call.ArgumentsJson, toolCts.Token);
                        sw.Stop();
                        trace.Add(new ToolCallTrace(call.Id, call.ToolName, call.ArgumentsJson, result, sw.ElapsedMilliseconds));
                        toolResultMessages.Add(result);
                        consecutiveToolFailures = 0;

                        if (onStatus != null)
                            await onStatus($"step_{iteration}", $"Executed {call.ToolName}.", ct);
                    }
                    catch (OperationCanceledException) when (!ct.IsCancellationRequested)
                    {
                        // Tool timeout (not user cancel)
                        sw.Stop();
                        var errMsg = $"Tool {call.ToolName} timed out after {sw.ElapsedMilliseconds}ms";
                        trace.Add(new ToolCallTrace(call.Id, call.ToolName, call.ArgumentsJson, errMsg, sw.ElapsedMilliseconds));
                        toolResultMessages.Add(errMsg);
                        consecutiveToolFailures++;
                        logger.LogWarning("Run {RunId}: tool {Tool} timed out", runId, call.ToolName);
                    }
                    catch (Exception ex)
                    {
                        sw.Stop();
                        var errMsg = $"Tool {call.ToolName} error: {ex.Message}";
                        trace.Add(new ToolCallTrace(call.Id, call.ToolName, call.ArgumentsJson, errMsg, sw.ElapsedMilliseconds));
                        toolResultMessages.Add(errMsg);
                        consecutiveToolFailures++;
                        logger.LogError(ex, "Run {RunId}: tool {Tool} threw", runId, call.ToolName);
                    }
                }

                if (consecutiveToolFailures >= 2)
                {
                    return new RunResult(runId, RunStatus.HaltedToolFailure, null,
                        "Two consecutive tool failures.", totalUsage, trace, SystemPromptHash);
                }
            }

            messages.Add(new("assistant", JsonSerializer.Serialize(turn.ToolCalls)));
            messages.Add(new("user", string.Join("\n---\n", toolResultMessages)));

            continueLoop:;
        }

        // R1: step limit
        logger.LogWarning("Run {RunId}: step limit reached", runId);
        return new RunResult(runId, RunStatus.HaltedStepLimit, null,
            "Reached maximum step limit.", totalUsage, trace, SystemPromptHash);
    }

    IReadOnlyList<ToolDefinition> GetToolDefinitions() =>
        _tools.Values.Select(t => t.Definition).ToList();

    static string BuildUserMessage(string prompt, SelectionSchema schema)
    {
        var sb = new StringBuilder();
        sb.AppendLine(prompt);
        sb.AppendLine();
        sb.AppendLine("**Selected range schema:**");
        sb.AppendLine($"- Workbook: {schema.Workbook}");
        sb.AppendLine($"- Sheet: {schema.Sheet}");
        sb.AppendLine($"- Range: {schema.RangeA1}");
        sb.AppendLine($"- Rows: {schema.RowCount}");
        sb.AppendLine("- Columns:");
        foreach (var col in schema.Columns)
        {
            var unp = col.UnparseableCount > 0 ? $" ({col.UnparseableCount} unparseable)" : "";
            sb.AppendLine($"  - `{col.Name}` ({col.InferredType}) [col {col.ColumnLetter}]{unp}");
        }
        return sb.ToString();
    }

    static string LoadSystemPrompt()
    {
        // Embedded as a file in the assembly; fall back to inline if not found
        var asm = typeof(AgentRunner).Assembly;
        var resource = asm.GetManifestResourceNames()
            .FirstOrDefault(n => n.EndsWith("agent-system.md", StringComparison.OrdinalIgnoreCase));
        if (resource != null)
        {
            using var stream = asm.GetManifestResourceStream(resource)!;
            using var reader = new StreamReader(stream);
            return reader.ReadToEnd();
        }
        return FallbackSystemPrompt;
    }

    static string ComputeHash(string text)
    {
        var bytes = SHA256.HashData(Encoding.UTF8.GetBytes(text));
        return Convert.ToHexString(bytes).ToLowerInvariant();
    }

    static string CanonicalJson(string json)
    {
        try
        {
            var doc = JsonDocument.Parse(json);
            return JsonSerializer.Serialize(doc, new JsonSerializerOptions { WriteIndented = false });
        }
        catch
        {
            return json;
        }
    }

    const string FallbackSystemPrompt = """
        You are an audit assistant. You NEVER compute numeric values yourself — you write SQL queries
        and use execute_ledger_query to compute them. DuckDB runs the math.

        Rules:
        - Always CAST monetary columns: CAST(col AS DECIMAL(28,2))
        - Every proposal MUST cite the SQL query and source that produced the value
        - If you cannot produce a verifiable citation, return a text explanation instead of a proposal
        - Output proposals ONLY via the emit_proposals tool — never in free text

        The table `selected_range` contains the user's current Excel selection.
        Use read_csv_auto('<path>') to read CSV files from the engagement folder.
        """;
}
