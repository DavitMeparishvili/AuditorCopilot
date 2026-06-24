using System.Text.Json;
using AuditorCopilot.Core.Agent;
using AuditorCopilot.Core.Models;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace AuditorCopilot.Core.Tests;

/// <summary>
/// Phase 5: agent/chat mode structural tool-filtering (D62) and preset routing / model_used (D60/D61).
/// Reuses the test doubles in <see cref="AgentRunnerTests"/> (same assembly).
/// </summary>
public sealed class RunModeAndPresetTests
{
    static SelectionSchema Schema() => new(
        [new ColumnInfo("amount", "Amount", "D", "DECIMAL(28,2)", 0)], 1, "A1:D2", "Recon", "WP.xlsx");

    sealed class FakeLettersTool : IToolHandler
    {
        public string ToolName => "generate_confirmation_letters";
        public ToolDefinition Definition => new("generate_confirmation_letters", "writes letters", """{"type":"object","properties":{}}""");
        public Task<string> ExecuteAsync(string argumentsJson, CancellationToken ct) =>
            Task.FromResult("""{"_generation_result":true,"documents":[],"skipped":[],"output_folder":"x"}""");
    }

    static AgentRunner Runner(ILlmGateway gateway, string modelId = "test-model",
        IReadOnlyDictionary<string, string>? presetMap = null) =>
        new(new StubGatewayResolver(gateway, modelId, presetToModel: presetMap),
            [], new ProposalValidator(NullLogger<ProposalValidator>.Instance),
            Options.Create(new AgentOptions()), NullLogger<AgentRunner>.Instance);

    // ── Chat mode withholds write tools structurally ──

    [Fact]
    public async Task ChatMode_WriteTools_AbsentFromToolDefs()
    {
        var gateway = new CapturingGateway(new LlmTurnResult([], "informational answer", TokenUsage.Zero));
        var runner = Runner(gateway);
        var perRun = new List<IToolHandler> { new EchoTool(), new FakeLettersTool() };

        var result = await runner.RunAsync("r", "explain clause 4.2", Schema(), "preset",
            null, null, CancellationToken.None, perRunTools: perRun, mode: RunMode.Chat);

        Assert.Equal(RunStatus.CompletedWithMessage, result.Status);
        var toolNames = gateway.LastRequest!.Tools.Select(t => t.Name).ToList();
        Assert.DoesNotContain("emit_proposals", toolNames);
        Assert.DoesNotContain("generate_confirmation_letters", toolNames);
        Assert.Contains("echo_tool", toolNames); // read/analysis tools remain
    }

    [Fact]
    public async Task AgentMode_WriteTools_PresentInToolDefs()
    {
        var gateway = new CapturingGateway(new LlmTurnResult([], "ok", TokenUsage.Zero));
        var runner = Runner(gateway);
        var perRun = new List<IToolHandler> { new EchoTool(), new FakeLettersTool() };

        await runner.RunAsync("r", "reconcile", Schema(), "preset",
            null, null, CancellationToken.None, perRunTools: perRun, mode: RunMode.Agent);

        var toolNames = gateway.LastRequest!.Tools.Select(t => t.Name).ToList();
        Assert.Contains("emit_proposals", toolNames);
        Assert.Contains("generate_confirmation_letters", toolNames);
    }

    [Fact]
    public async Task ChatMode_ModelTriesToWrite_HandledAsUnknownTool_EndsInformational()
    {
        // Turn 1: model (wrongly) calls emit_proposals → unknown tool in chat mode.
        // Turn 2: model replies in plain text → CompletedWithMessage.
        var gateway = new ScriptedGateway([
            new LlmTurnResult([new ToolCall("c1", "emit_proposals", "{}")], null, TokenUsage.Zero),
            new LlmTurnResult([], "Here is the explanation.", TokenUsage.Zero),
        ]);
        var runner = Runner(gateway);

        var result = await runner.RunAsync("r", "explain", Schema(), "preset",
            null, null, CancellationToken.None, mode: RunMode.Chat);

        Assert.Equal(RunStatus.CompletedWithMessage, result.Status);
        Assert.Equal("Here is the explanation.", result.Message);
    }

    // ── Preset routing / model_used ──

    [Fact]
    public async Task Preset_ResolvedOnce_AtStart()
    {
        var resolver = new StubGatewayResolver(new CapturingGateway(new LlmTurnResult([], "ok", TokenUsage.Zero)));
        var runner = new AgentRunner(resolver, [], new ProposalValidator(NullLogger<ProposalValidator>.Instance),
            Options.Create(new AgentOptions()), NullLogger<AgentRunner>.Instance);

        await runner.RunAsync("r", "x", Schema(), "claude-opus-deep", null, null, CancellationToken.None);

        Assert.Equal("claude-opus-deep", resolver.LastPresetId);
    }

    [Fact]
    public async Task Preset_RoutesToResolvedModel()
    {
        var gateway = new CapturingGateway(new LlmTurnResult([], "ok", TokenUsage.Zero));
        var map = new Dictionary<string, string> { ["fast"] = "claude-sonnet-4-6", ["deep"] = "claude-opus-4-8" };
        var runner = Runner(gateway, presetMap: map);

        await runner.RunAsync("r", "x", Schema(), "deep", null, null, CancellationToken.None);
        Assert.Equal("claude-opus-4-8", gateway.LastRequest!.ModelId);
    }

    [Fact]
    public async Task ConfigError_OnResolve_ReturnsFailedNotThrow()
    {
        var runner = new AgentRunner(new ThrowingResolver(), [], new ProposalValidator(NullLogger<ProposalValidator>.Instance),
            Options.Create(new AgentOptions()), NullLogger<AgentRunner>.Instance);

        var result = await runner.RunAsync("r", "x", Schema(), "preset", null, null, CancellationToken.None);
        Assert.Equal(RunStatus.Failed, result.Status);
        Assert.Contains("No Anthropic API key", result.Message);
    }

    sealed class ThrowingResolver : ILlmGatewayResolver
    {
        public IReadOnlyList<ModelPreset> Presets { get; } = [];
        public string DefaultPresetId => "default";
        public ResolvedGateway Resolve(string? presetId) =>
            throw new AuditorCopilot.Core.Models.ConfigurationException("No Anthropic API key configured.");
    }
}
