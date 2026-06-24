using System.Text.Json;
using AuditorCopilot.Core.Agent;
using AuditorCopilot.Core.Models;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace AuditorCopilot.Core.Tests;

public sealed class AgentRunnerTests
{
    static SelectionSchema Schema() => new(
        [new ColumnInfo("amount", "Amount", "D", "DECIMAL(28,2)", 0)],
        100, "A1:D120", "Recon", "WP.xlsx");

    AgentRunner BuildRunner(ILlmGateway gateway, AgentOptions? opts = null)
    {
        var tools = new List<IToolHandler> { new EchoTool() };
        var validator = new ProposalValidator(NullLogger<ProposalValidator>.Instance);
        return new AgentRunner(
            new StubGatewayResolver(gateway),
            tools,
            validator,
            Options.Create(opts ?? new AgentOptions()),
            NullLogger<AgentRunner>.Instance);
    }

    // ── Happy path: scripted tool call → emit_proposals ──

    [Fact]
    public async Task HappyPath_ReturnsProposalsReady()
    {
        var sql = "SELECT amount FROM selected_range";
        var gateway = new ScriptedGateway([
            // Turn 1: tool call — args include 'sql' so citation validator can find it in the trace
            new LlmTurnResult(
                [new ToolCall("c1", "echo_tool", JsonSerializer.Serialize(new { sql, text = "hello" }))],
                null,
                new TokenUsage(100, 50, 0.01m)),
            // Turn 2: emit_proposals
            new LlmTurnResult(
                [new ToolCall("c2", "emit_proposals", JsonSerializer.Serialize(new
                {
                    proposals = new[]
                    {
                        new
                        {
                            proposal_id = "p1",
                            action = "update_cell",
                            cell = "D45",
                            value_kind = "value",
                            old_value = "5000.00",
                            new_value = "4750.00",
                            reasoning = "Bank shows 4750",
                            sql
                        }
                    }
                }))],
                null,
                new TokenUsage(200, 100, 0.02m))
        ]);

        var runner = BuildRunner(gateway);
        var result = await runner.RunAsync("run1", "Find variances", Schema(), "claude-sonnet-4-6",
            null, null, CancellationToken.None);

        Assert.Equal(RunStatus.ProposalsReady, result.Status);
        Assert.NotNull(result.Proposals);
        Assert.Single(result.Proposals);
        Assert.Equal(300, result.TotalUsage.PromptTokens);
        Assert.Equal(150, result.TotalUsage.CompletionTokens);
    }

    // ── Multi-turn: conversation history is seeded ahead of the current prompt ──

    [Fact]
    public async Task ConversationHistory_SeededBeforeCurrentPrompt()
    {
        var gateway = new CapturingGateway(new LlmTurnResult([], "ok", TokenUsage.Zero));
        var runner = BuildRunner(gateway);

        var history = new List<LlmMessage>
        {
            new("user", "Generate confirmation letters"),
            new("assistant", "What is your audit firm name?"),
        };

        await runner.RunAsync("run1", "Acme & Partners LLP", Schema(), "m",
            null, null, CancellationToken.None, conversationHistory: history);

        var sent = gateway.LastRequest!.Messages;
        Assert.Equal(3, sent.Count);
        Assert.Equal("Generate confirmation letters", sent[0].Content);
        Assert.Equal("assistant", sent[1].Role);
        Assert.Equal("What is your audit firm name?", sent[1].Content);
        // The current prompt is always the final user message and carries the selection schema.
        Assert.Equal("user", sent[2].Role);
        Assert.StartsWith("Acme & Partners LLP", sent[2].Content);
    }

    [Fact]
    public async Task NoHistory_OnlyCurrentPromptSent()
    {
        var gateway = new CapturingGateway(new LlmTurnResult([], "ok", TokenUsage.Zero));
        var runner = BuildRunner(gateway);

        await runner.RunAsync("run1", "Find variances", Schema(), "m", null, null, CancellationToken.None);

        Assert.Single(gateway.LastRequest!.Messages);
    }

    // ── R1: step limit ──

    [Fact]
    public async Task R1_StepLimitHalts()
    {
        var gateway = new InfiniteLoopGateway();
        var runner = BuildRunner(gateway, new AgentOptions { MaxIterations = 3, RepeatThreshold = 99 });
        var result = await runner.RunAsync("run1", "x", Schema(), "m", null, null, CancellationToken.None);
        Assert.Equal(RunStatus.HaltedStepLimit, result.Status);
    }

    // ── R2: repeat detection ──

    [Fact]
    public async Task R2_RepeatDetected()
    {
        // Same tool + args every turn
        var call = new ToolCall("c1", "echo_tool", JsonSerializer.Serialize(new { text = "identical" }));
        var gateway = new ConstantGateway(new LlmTurnResult([call], null, TokenUsage.Zero));
        var runner = BuildRunner(gateway, new AgentOptions { RepeatThreshold = 3 });
        var result = await runner.RunAsync("run1", "x", Schema(), "m", null, null, CancellationToken.None);
        Assert.Equal(RunStatus.HaltedLoopDetected, result.Status);
    }

    // ── R5: cancellation ──

    [Fact]
    public async Task R5_CancellationHonoured()
    {
        using var cts = new CancellationTokenSource();
        var gateway = new CancelOnCallGateway(cts);
        var runner = BuildRunner(gateway);
        await Assert.ThrowsAsync<OperationCanceledException>(() =>
            runner.RunAsync("run1", "x", Schema(), "m", null, null, cts.Token));
    }

    // ── R6: LLM unreachable ──

    [Fact]
    public async Task R6_LlmUnreachable()
    {
        var gateway = new UnreachableGateway();
        var runner = BuildRunner(gateway);
        var result = await runner.RunAsync("run1", "x", Schema(), "m", null, null, CancellationToken.None);
        Assert.Equal(RunStatus.FailedLlmUnreachable, result.Status);
    }

    // ── Pure text response ──

    [Fact]
    public async Task PureText_CompletedWithMessage()
    {
        var gateway = new ScriptedGateway([
            new LlmTurnResult([], "No variances found.", TokenUsage.Zero)
        ]);
        var runner = BuildRunner(gateway);
        var result = await runner.RunAsync("run1", "x", Schema(), "m", null, null, CancellationToken.None);
        Assert.Equal(RunStatus.CompletedWithMessage, result.Status);
        Assert.Equal("No variances found.", result.Message);
    }
}

// ── Test doubles ──

/// <summary>
/// One-line shim that wraps a mock <see cref="ILlmGateway"/> in an <see cref="ILlmGatewayResolver"/>
/// (§4.1 risk mitigation): all Phase 1–4 AgentRunner tests inject this around their scripted gateway.
/// Optionally maps presetId → modelId so preset-routing tests can assert the resolved model.
/// </summary>
sealed class StubGatewayResolver(
    ILlmGateway gateway,
    string modelId = "test-model",
    string provider = "anthropic",
    string defaultPresetId = "default",
    IReadOnlyDictionary<string, string>? presetToModel = null) : ILlmGatewayResolver
{
    public ILlmGateway? LastResolvedGateway { get; private set; }
    public string? LastPresetId { get; private set; }

    public IReadOnlyList<ModelPreset> Presets { get; } =
        [new ModelPreset { Id = defaultPresetId, DisplayName = defaultPresetId, Provider = provider, ModelId = modelId }];

    public string DefaultPresetId => defaultPresetId;

    public ResolvedGateway Resolve(string? presetId)
    {
        LastPresetId = presetId;
        LastResolvedGateway = gateway;
        var m = presetId is not null && presetToModel is not null && presetToModel.TryGetValue(presetId, out var mapped)
            ? mapped : modelId;
        return new ResolvedGateway(gateway, m, LlmRequestSettings.Default, presetId ?? defaultPresetId, provider);
    }
}

sealed class EchoTool : IToolHandler
{
    public string ToolName => "echo_tool";
    public ToolDefinition Definition => new("echo_tool", "Echoes input", """{"type":"object","properties":{"text":{"type":"string"}},"required":["text"]}""");
    public Task<string> ExecuteAsync(string argumentsJson, CancellationToken ct) =>
        Task.FromResult($"{{\"echo\":{argumentsJson}}}");
}

sealed class ScriptedGateway(IReadOnlyList<LlmTurnResult> turns) : ILlmGateway
{
    int _idx;
    public Task<LlmTurnResult> CompleteAsync(LlmRequest r, CancellationToken ct) =>
        Task.FromResult(turns[Math.Min(_idx++, turns.Count - 1)]);
    public Task<bool> IsReachableAsync(CancellationToken ct) => Task.FromResult(true);
}

sealed class CapturingGateway(LlmTurnResult turn) : ILlmGateway
{
    public LlmRequest? LastRequest { get; private set; }
    public Task<LlmTurnResult> CompleteAsync(LlmRequest r, CancellationToken ct)
    {
        LastRequest = r;
        return Task.FromResult(turn);
    }
    public Task<bool> IsReachableAsync(CancellationToken ct) => Task.FromResult(true);
}

sealed class InfiniteLoopGateway : ILlmGateway
{
    public Task<LlmTurnResult> CompleteAsync(LlmRequest r, CancellationToken ct) =>
        Task.FromResult(new LlmTurnResult(
            [new ToolCall("c", "echo_tool", """{"text":"x"}""")],
            null, TokenUsage.Zero));
    public Task<bool> IsReachableAsync(CancellationToken ct) => Task.FromResult(true);
}

sealed class ConstantGateway(LlmTurnResult turn) : ILlmGateway
{
    public Task<LlmTurnResult> CompleteAsync(LlmRequest r, CancellationToken ct) => Task.FromResult(turn);
    public Task<bool> IsReachableAsync(CancellationToken ct) => Task.FromResult(true);
}

sealed class CancelOnCallGateway(CancellationTokenSource cts) : ILlmGateway
{
    public Task<LlmTurnResult> CompleteAsync(LlmRequest r, CancellationToken ct)
    {
        cts.Cancel();
        ct.ThrowIfCancellationRequested();
        return Task.FromResult(new LlmTurnResult([], null, TokenUsage.Zero));
    }
    public Task<bool> IsReachableAsync(CancellationToken ct) => Task.FromResult(true);
}

sealed class UnreachableGateway : ILlmGateway
{
    public Task<LlmTurnResult> CompleteAsync(LlmRequest r, CancellationToken ct) =>
        throw new LlmUnreachableException("Test: unreachable");
    public Task<bool> IsReachableAsync(CancellationToken ct) => Task.FromResult(false);
}
