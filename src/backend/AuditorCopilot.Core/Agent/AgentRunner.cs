using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using AuditorCopilot.Core.Models;
using AuditorCopilot.Core.Rag;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace AuditorCopilot.Core.Agent;

public delegate Task RunStatusCallback(string step, string message, CancellationToken ct);
public delegate Task TokenStreamCallback(string delta, CancellationToken ct);

public sealed class AgentRunner(
    ILlmGatewayResolver gatewayResolver,
    IEnumerable<IToolHandler> tools,
    IProposalValidator proposalValidator,
    IOptions<AgentOptions> options,
    ILogger<AgentRunner> logger)
{
    static readonly string Phase1PromptText = LoadPrompt("agent-system.md", FallbackSystemPrompt);
    static readonly string Phase1PromptHash = ComputeHash(Phase1PromptText);
    // Phase 2 prompt carries a {{registeredFilesSummary}} placeholder substituted per-run.
    static readonly string Phase2PromptTemplate = LoadPrompt("agent-system-v2.md", FallbackSystemPrompt);
    // Phase 3 prompt extends Phase 2 with letter-generation instructions.
    static readonly string Phase3PromptTemplate = LoadPrompt("agent-system-v3.md", Phase2PromptTemplate);
    // Phase 4 (3.5) prompt: binding-driven — agent no longer maps columns to placeholders.
    static readonly string Phase4PromptTemplate = LoadPrompt("agent-system-v4.md", Phase3PromptTemplate);
    // Phase 4 (RAG) prompt v5 (D58): extends the latest letters prompt with the RAG tool guidance,
    // untrusted-content rule, two-tier/conflict rule, and mixed-query guidance. Used whenever the RAG
    // tools are registered.
    static readonly string RagPromptTemplate = LoadPrompt("agent-system-v5.md", Phase4PromptTemplate);
    // Phase 5 prompt v6 (D6B): extends v5 with {{enabledSkillInstructions}} + {{modeGuidance}}
    // placeholders. Used whenever skills are enabled or mode=chat; otherwise the v2–v5 ladder applies
    // and the run degrades to prior behavior.
    static readonly string Phase5PromptTemplate = LoadPrompt("agent-system-v6.md", RagPromptTemplate);

    const string ChatModeGuidance =
        "# Chat mode\n" +
        "You are answering a question. Do NOT propose cell writes or generate documents (those tools are\n" +
        "unavailable in this mode). Answer concisely; for document questions use search_documents then\n" +
        "answer_question with citations, or reply in plain text if nothing supports an answer.";

    const string AgentModeGuidance =
        "# Agent mode\n" +
        "You may run a multi-step plan and propose changes. Narrate each step briefly. Every cell change must\n" +
        "go through emit_proposals (diff cards); every document via generate_confirmation_letters. Never write\n" +
        "without a citation. Stop and ask in plain text if you hit an ambiguity that needs a human decision.";

    readonly AgentOptions _options = options.Value;
    readonly IReadOnlyDictionary<string, IToolHandler> _tools =
        tools.ToDictionary(t => t.ToolName, StringComparer.OrdinalIgnoreCase);

    // Flat schema — one level of nesting only. Gemini's OpenAI-compatible endpoint
    // reliably fails (MALFORMED_FUNCTION_CALL) on schemas with objects nested inside
    // array items. workbook/sheet are injected server-side from SelectionSchema.
    static readonly ToolDefinition EmitProposalsDefinition = new(
        "emit_proposals",
        "Submit proposed cell changes backed by SQL evidence. Call this once when you have findings.",
        """
        {
          "type": "object",
          "properties": {
            "proposals": {
              "type": "array",
              "description": "List of proposed cell corrections.",
              "items": {
                "type": "object",
                "properties": {
                  "proposal_id": { "type": "string", "description": "Unique short ID, e.g. p1" },
                  "cell":        { "type": "string", "description": "A1 cell address to update, e.g. D20" },
                  "old_value":   { "type": "string", "description": "Current cell value (exact)" },
                  "new_value":   { "type": "string", "description": "Corrected value" },
                  "reasoning":   { "type": "string", "description": "Why this change is needed" },
                  "sql":         { "type": "string", "description": "The exact SQL query that found this discrepancy" },
                  "match_confidence": { "type": "number", "description": "Optional: for fuzzy-matched proposals, the confidence (0.0–1.0) returned by find_fuzzy_matches. Must be at or above the configured threshold." },
                  "matched_on":       { "type": "string", "description": "Optional: the column matched on (e.g. 'vendor') when match_confidence is set" }
                },
                "required": ["proposal_id", "cell", "old_value", "new_value", "reasoning", "sql"]
              }
            }
          },
          "required": ["proposals"]
        }
        """);

    public async Task<RunResult> RunAsync(
        string runId,
        string userPrompt,
        SelectionSchema selectionSchema,
        string? presetId,
        RunStatusCallback? onStatus,
        TokenStreamCallback? onToken,
        CancellationToken ct,
        IReadOnlyList<IToolHandler>? perRunTools = null,
        IReadOnlyList<EngagementFileInfo>? availableFiles = null,
        string? registeredFilesSummary = null,
        string? materialityThreshold = null,
        string? auditFirmName = null,
        string? confirmationDeadline = null,
        string? letterDate = null,
        string? balanceAsOfDate = null,
        string? confirmationReplyEmail = null,
        IReadOnlyList<LlmMessage>? conversationHistory = null,
        RunMode mode = RunMode.Agent,
        string? enabledSkillInstructions = null)
    {
        // Phase 5 (D61): resolve the preset to a concrete gateway + model ONCE, at the top — so an
        // in-flight run finishes on its starting preset even if the user switches mid-session. A missing
        // provider key surfaces as a clear config failure, not a 500.
        ResolvedGateway resolved;
        try
        {
            resolved = gatewayResolver.Resolve(presetId);
        }
        catch (ConfigurationException ex)
        {
            logger.LogError(ex, "Preset resolution failed on run {RunId}", runId);
            return new RunResult(runId, RunStatus.Failed, null, ex.Message,
                TokenUsage.Zero, [], "");
        }
        var gateway = resolved.Gateway;
        var modelId = resolved.ModelId;

        // Per-run tools (e.g. ExecuteLedgerQueryTool with the run's DuckDB connection) take
        // precedence over DI-injected tools; this allows the controller to wire the correct
        // connection without breaking the AgentRunner's testability via constructor injection.
        // Phase 5 (D62): chat mode withholds ALL write/terminal-write tools structurally — emit_proposals
        // and generate_confirmation_letters never reach the model's tool set (neither the defs nor
        // dispatch), so chat cannot write a cell or generate a document. answer_question stays available
        // in both modes (it is read-only).
        var writeToolsWithheld = mode == RunMode.Chat;

        var effectiveTools = perRunTools is { Count: > 0 }
            ? perRunTools
                .Where(t => !(writeToolsWithheld &&
                    t.ToolName.Equals("generate_confirmation_letters", StringComparison.OrdinalIgnoreCase)))
                .ToDictionary(t => t.ToolName, StringComparer.OrdinalIgnoreCase)
            : _tools;

        // Phase 5 (D64): skills are active when a non-empty instruction block was supplied.
        var skillsEnabled = !string.IsNullOrWhiteSpace(enabledSkillInstructions)
            && !string.Equals(enabledSkillInstructions, "(no skills enabled)", StringComparison.Ordinal);

        // Phase 4: when search_documents is registered, the RAG path is active — select prompt v5 and
        // expose the terminal answer_question tool (D57/D58).
        var ragActive = effectiveTools.ContainsKey("search_documents");

        // Phase 2: when a registered-file summary is supplied, use the v2 prompt with the summary
        // substituted in, and hash the substituted text — so the prompt hash changes when the
        // registered files change (T-241 determinism check). Phase 1 uses the static prompt.
        // Phase 5 (D6B): v6 is used whenever a Phase 5 feature is in play (skills enabled or chat mode).
        // Otherwise the prior ladder + Phase 1 fallback apply unchanged, so existing behavior is preserved.
        var usePhase5Prompt = mode == RunMode.Chat || skillsEnabled;

        string systemPromptText, systemPromptHash;
        if (usePhase5Prompt || registeredFilesSummary is not null)
        {
            // Phase 5: v6 (superset of v5) when skills/chat in play.
            // Phase 3.5: use v4 prompt when bindings are active (summary contains "binding-driven").
            // Phase 3: v3 prompt when generate_confirmation_letters tool is registered (no bindings).
            // Phase 2: v2 prompt for reconciliation-only runs.
            string template;
            if (usePhase5Prompt)
                template = Phase5PromptTemplate;
            else if (ragActive)
                template = RagPromptTemplate;
            else if (effectiveTools.ContainsKey("generate_confirmation_letters") &&
                registeredFilesSummary!.Contains("binding-driven", StringComparison.Ordinal))
                template = Phase4PromptTemplate;
            else if (effectiveTools.ContainsKey("generate_confirmation_letters"))
                template = Phase3PromptTemplate;
            else
                template = Phase2PromptTemplate;

            systemPromptText = template
                .Replace("{{registeredFilesSummary}}", registeredFilesSummary ?? "(no registered files)")
                .Replace("{{materialityThreshold}}", materialityThreshold ?? "unconfigured")
                .Replace("{{auditFirmName}}", auditFirmName ?? "unconfigured — ask the user before generating")
                .Replace("{{confirmationDeadline}}", confirmationDeadline ?? "unconfigured — ask the user before generating")
                .Replace("{{letterDate}}", letterDate ?? "today's date")
                .Replace("{{balanceAsOfDate}}", balanceAsOfDate ?? "unconfigured — ask the user before generating")
                .Replace("{{confirmationReplyEmail}}", confirmationReplyEmail ?? "unconfigured — ask the user before generating")
                // Phase 5 placeholders (no-op on v2–v5 templates that lack them; hashed into the prompt hash).
                .Replace("{{modeGuidance}}", mode == RunMode.Chat ? ChatModeGuidance : AgentModeGuidance)
                .Replace("{{enabledSkillInstructions}}", enabledSkillInstructions ?? "(no skills enabled)");
            systemPromptHash = ComputeHash(systemPromptText);
        }
        else
        {
            systemPromptText = Phase1PromptText;
            systemPromptHash = Phase1PromptHash;
        }

        // Seed with any prior conversation turns (multi-turn, Option A) so the model has the
        // context of an exchange it is continuing; the current prompt (carrying the selection
        // schema and available files) is always the final user message.
        var messages = new List<LlmMessage>();
        if (conversationHistory is { Count: > 0 })
            messages.AddRange(conversationHistory);
        messages.Add(new("user", BuildUserMessage(userPrompt, selectionSchema, availableFiles)));

        var trace = new List<ToolCallTrace>();
        var totalUsage = TokenUsage.Zero;
        var repeatTracker = new Dictionary<string, int>(StringComparer.Ordinal);
        var consecutiveToolFailures = 0;
        var repromptCount = 0;

        // answer_question (terminal, D57) is exposed only on the RAG path; it is intercepted below
        // like emit_proposals, never dispatched as a normal tool.
        // Phase 5 (D62): generate_confirmation_letters is already absent from effectiveTools in chat mode;
        // emit_proposals (a synthetic def) is appended only in agent mode.
        var toolDefs = effectiveTools.Values.Select(t => t.Definition).ToList();
        if (!writeToolsWithheld) toolDefs.Add(EmitProposalsDefinition);
        if (ragActive) toolDefs.Add(AnswerQuestionTool.Definition);

        for (var iteration = 0; iteration < _options.MaxIterations; iteration++)
        {
            ct.ThrowIfCancellationRequested();

            LlmTurnResult turn;
            try
            {
                turn = await gateway.CompleteAsync(
                    new LlmRequest(systemPromptText, messages, toolDefs, modelId), ct);
            }
            catch (LlmUnreachableException ex)
            {
                logger.LogError(ex, "LLM unreachable on run {RunId}", runId);
                return new RunResult(runId, RunStatus.FailedLlmUnreachable, null,
                    ex.Message, totalUsage, trace, systemPromptHash);
            }

            totalUsage += turn.Usage;

            if (turn.ToolCalls.Count == 0)
            {
                // Pure text response — informational, no proposals
                if (onToken != null && turn.Text is { Length: > 0 })
                    await onToken(turn.Text, ct);
                return new RunResult(runId, RunStatus.CompletedWithMessage, null,
                    turn.Text, totalUsage, trace, systemPromptHash);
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
                        $"Repeated call to {call.ToolName} detected.", totalUsage, trace, systemPromptHash);
                }

                // Phase 5 (D62): the write-tool intercepts are gated on agent mode. In chat mode the tool
                // was never offered, so a model attempt to call it falls through to unknown-tool handling.
                if (!writeToolsWithheld && call.ToolName.Equals("emit_proposals", StringComparison.OrdinalIgnoreCase))
                {
                    // R4 re-prompt logic
                    var (proposals, errors) = proposalValidator.Validate(
                        runId, call.ArgumentsJson, selectionSchema, trace);

                    if (errors.Count > 0)
                    {
                        if (repromptCount >= _options.RepromptCap)
                        {
                            return new RunResult(runId, RunStatus.HaltedMalformedOutput, null,
                                "Proposal validation failed after max re-prompts.", totalUsage, trace, systemPromptHash);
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
                        totalUsage, trace, systemPromptHash);
                }

                // Phase 4: answer_question is a terminal tool (D57). Validate citations against the
                // run trace (citation-or-refuse, §8.2 M3 / §8.3 L2); success ends the run with a cited
                // answer, validation failure re-prompts (R4). The refusal path is a plain-text turn
                // (zero tool calls), already handled above as CompletedWithMessage.
                if (ragActive && call.ToolName.Equals(AnswerQuestionTool.Name, StringComparison.OrdinalIgnoreCase))
                {
                    var outcome = AnswerQuestionTool.Validate(call.ArgumentsJson, trace);
                    if (outcome.Errors.Count > 0)
                    {
                        if (repromptCount >= _options.RepromptCap)
                        {
                            return new RunResult(runId, RunStatus.HaltedMalformedOutput, null,
                                "answer_question validation failed after max re-prompts: " +
                                string.Join("; ", outcome.Errors), totalUsage, trace, systemPromptHash);
                        }
                        repromptCount++;
                        messages.Add(new("assistant", JsonSerializer.Serialize(turn.ToolCalls)));
                        messages.Add(new("user",
                            "answer_question had validation errors. Fix and retry, or reply in plain text " +
                            "if you cannot cite a retrieved passage:\n" + string.Join("\n", outcome.Errors)));
                        if (onStatus != null)
                            await onStatus($"step_{iteration}",
                                $"Answer validation failed, re-prompting ({repromptCount}/{_options.RepromptCap})...", ct);
                        goto continueLoop;
                    }

                    return new RunResult(runId, RunStatus.AnswerReady, null, null,
                        totalUsage, trace, systemPromptHash, null, outcome.Result);
                }

                // Phase 3: generate_confirmation_letters is a terminal tool (D37).
                // Execute it through the normal tool dispatch; then inspect the result to
                // distinguish validation errors (→ R4 re-prompt) from success (→ DocumentsGenerated).
                if (!writeToolsWithheld && call.ToolName.Equals("generate_confirmation_letters", StringComparison.OrdinalIgnoreCase))
                {
                    if (!effectiveTools.TryGetValue(call.ToolName, out var genHandler))
                    {
                        toolResultMessages.Add("generate_confirmation_letters tool is not registered for this run");
                        consecutiveToolFailures++;
                        goto afterToolCall;
                    }

                    string genResult;
                    var sw2 = System.Diagnostics.Stopwatch.StartNew();
                    try
                    {
                        using var genCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                        genCts.CancelAfter(TimeSpan.FromMinutes(5)); // generous timeout for file generation
                        genResult = await genHandler.ExecuteAsync(call.ArgumentsJson, genCts.Token);
                        sw2.Stop();
                        trace.Add(new ToolCallTrace(call.Id, call.ToolName, call.ArgumentsJson, genResult, sw2.ElapsedMilliseconds));
                    }
                    catch (OperationCanceledException) when (!ct.IsCancellationRequested)
                    {
                        sw2.Stop();
                        return new RunResult(runId, RunStatus.HaltedToolFailure, null,
                            "generate_confirmation_letters timed out.", totalUsage, trace, systemPromptHash);
                    }
                    catch (Exception ex)
                    {
                        sw2.Stop();
                        logger.LogError(ex, "Run {RunId}: generate_confirmation_letters threw", runId);
                        return new RunResult(runId, RunStatus.HaltedToolFailure, null,
                            ex.Message, totalUsage, trace, systemPromptHash);
                    }

                    // Check for validation errors (R4 re-prompt rail).
                    try
                    {
                        using var genDoc = System.Text.Json.JsonDocument.Parse(genResult);
                        if (genDoc.RootElement.TryGetProperty("validation_errors", out var errsElem))
                        {
                            var errList = errsElem.EnumerateArray()
                                .Select(e => e.GetString() ?? "")
                                .Where(e => e.Length > 0)
                                .ToList();

                            var errMsg = string.Join("; ", errList);
                            if (repromptCount >= _options.RepromptCap)
                            {
                                logger.LogWarning("Run {RunId}: letter generation validation failed after max re-prompts: {Errors}",
                                    runId, errMsg);
                                return new RunResult(runId, RunStatus.HaltedMalformedOutput, null,
                                    $"Letter generation validation failed after max re-prompts: {errMsg}", totalUsage, trace, systemPromptHash);
                            }
                            repromptCount++;
                            logger.LogWarning("Run {RunId}: letter generation validation failed (re-prompt {N}/{Cap}): {Errors}",
                                runId, repromptCount, _options.RepromptCap, errMsg);
                            messages.Add(new("assistant", JsonSerializer.Serialize(turn.ToolCalls)));
                            messages.Add(new("user", $"generate_confirmation_letters validation errors. Fix and retry:\n{errMsg}"));
                            if (onStatus != null)
                                await onStatus($"step_{iteration}", $"Letter generation validation failed, re-prompting ({repromptCount}/{_options.RepromptCap})...", ct);
                            goto continueLoop;
                        }

                        // Success — parse DocumentGenerationResult.
                        if (genDoc.RootElement.TryGetProperty("_generation_result", out _))
                        {
                            var genDocResult = ParseGenerationResult(genDoc.RootElement);
                            return new RunResult(runId, RunStatus.DocumentsGenerated, null, null,
                                totalUsage, trace, systemPromptHash, genDocResult);
                        }
                    }
                    catch (System.Text.Json.JsonException)
                    {
                        // Malformed result from tool — treat as tool failure.
                    }

                    // Fallthrough: treat as a regular tool result (shouldn't happen in normal flow).
                    toolResultMessages.Add(genResult);
                    consecutiveToolFailures = 0;
                    goto afterToolCall;
                }

                // R3 per-tool timeout handled by tool itself; wrap with outer timeout
                if (!effectiveTools.TryGetValue(call.ToolName, out var handler))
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

                afterToolCall:
                if (consecutiveToolFailures >= 2)
                {
                    return new RunResult(runId, RunStatus.HaltedToolFailure, null,
                        "Two consecutive tool failures.", totalUsage, trace, systemPromptHash);
                }
            }

            messages.Add(new("assistant", JsonSerializer.Serialize(turn.ToolCalls)));
            messages.Add(new("user", string.Join("\n---\n", toolResultMessages)));

            continueLoop:;
        }

        // R1: step limit
        logger.LogWarning("Run {RunId}: step limit reached", runId);
        return new RunResult(runId, RunStatus.HaltedStepLimit, null,
            "Reached maximum step limit.", totalUsage, trace, systemPromptHash);
    }

    static string BuildUserMessage(string prompt, SelectionSchema schema,
        IReadOnlyList<EngagementFileInfo>? availableFiles)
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
        sb.AppendLine("  - `_row_num` (INTEGER) — Excel row number for this row; use it to build cell addresses for proposals (e.g. column D row 7 → cell \"D7\")");
        foreach (var col in schema.Columns)
        {
            var unp = col.UnparseableCount > 0 ? $" ({col.UnparseableCount} unparseable)" : "";
            sb.AppendLine($"  - `{col.Name}` ({col.InferredType}) [col {col.ColumnLetter}]{unp}");
        }

        if (availableFiles is { Count: > 0 })
        {
            sb.AppendLine();
            sb.AppendLine("**Available engagement files** (read via `read_csv_auto('<filename>')`; use these exact column names — do not invent columns):");
            sb.AppendLine("  **Important:** CSV files do NOT have a `_row_num` column. If you need a row number from a CSV file, generate one with `ROW_NUMBER() OVER () AS _row_num` in a CTE.");
            foreach (var f in availableFiles)
                sb.AppendLine($"  - `{f.FileName}` — columns: {string.Join(", ", f.Columns)}");
        }
        return sb.ToString();
    }

    static Core.LetterGeneration.DocumentGenerationResult ParseGenerationResult(
        System.Text.Json.JsonElement root)
    {
        var outputFolder = root.TryGetProperty("output_folder", out var of) ? of.GetString() ?? "" : "";
        var docs = new List<Core.LetterGeneration.GeneratedDocumentSummary>();
        var skipped = new List<Core.LetterGeneration.SkippedDocument>();

        if (root.TryGetProperty("documents", out var docsElem))
        {
            foreach (var d in docsElem.EnumerateArray())
            {
                docs.Add(new Core.LetterGeneration.GeneratedDocumentSummary(
                    d.TryGetProperty("doc_id",       out var di) ? di.GetString() ?? "" : "",
                    d.TryGetProperty("account_name", out var an) ? an.GetString() ?? "" : "",
                    d.TryGetProperty("balance",      out var ba) ? ba.GetString() ?? "" : "",
                    d.TryGetProperty("output_path",  out var op) ? op.GetString() ?? "" : ""));
            }
        }

        if (root.TryGetProperty("skipped", out var skippedElem))
        {
            foreach (var s in skippedElem.EnumerateArray())
            {
                skipped.Add(new Core.LetterGeneration.SkippedDocument(
                    s.TryGetProperty("account_name", out var an) ? an.GetString() ?? "" : "",
                    s.TryGetProperty("reason",       out var re) ? re.GetString() ?? "" : ""));
            }
        }

        return new Core.LetterGeneration.DocumentGenerationResult(docs, skipped, outputFolder);
    }

    static string LoadPrompt(string fileName, string fallback)
    {
        // Embedded as a file in the assembly; fall back to inline if not found.
        var asm = typeof(AgentRunner).Assembly;
        var resource = asm.GetManifestResourceNames()
            .FirstOrDefault(n => n.EndsWith("." + fileName, StringComparison.OrdinalIgnoreCase));
        if (resource != null)
        {
            using var stream = asm.GetManifestResourceStream(resource)!;
            using var reader = new StreamReader(stream);
            return reader.ReadToEnd();
        }
        return fallback;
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
