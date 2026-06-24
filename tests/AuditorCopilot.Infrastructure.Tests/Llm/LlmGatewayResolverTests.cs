using AuditorCopilot.Core.Agent;
using AuditorCopilot.Core.Models;
using AuditorCopilot.Infrastructure.Llm;
using Microsoft.Extensions.Options;

namespace AuditorCopilot.Infrastructure.Tests.Llm;

public sealed class LlmGatewayResolverTests
{
    sealed class FakeGateway : ILlmGateway
    {
        public Task<LlmTurnResult> CompleteAsync(LlmRequest r, CancellationToken ct) =>
            Task.FromResult(new LlmTurnResult([], "ok", TokenUsage.Zero));
        public Task<bool> IsReachableAsync(CancellationToken ct) => Task.FromResult(true);
    }

    sealed class CountingFactory(string provider, Func<ILlmGateway> create) : ILlmGatewayProviderFactory
    {
        public int Built { get; private set; }
        public string Provider { get; } = provider;
        public ILlmGateway Create() { Built++; return create(); }
    }

    static IOptions<LlmOptions> TwoPreset() => Options.Create(new LlmOptions
    {
        Presets =
        [
            new ModelPreset { Id = "claude-fast", DisplayName = "Claude (fast)", Provider = "anthropic", ModelId = "claude-sonnet-4-6" },
            new ModelPreset { Id = "gemini-flash", DisplayName = "Gemini Flash", Provider = "gemini", ModelId = "gemini-2.0-flash" },
        ],
        DefaultPresetId = "claude-fast",
    });

    [Fact]
    public void Presets_AndDefault_AreExposed()
    {
        var r = new LlmGatewayResolver(TwoPreset(),
            [new CountingFactory("anthropic", () => new FakeGateway()), new CountingFactory("gemini", () => new FakeGateway())]);
        Assert.Equal(2, r.Presets.Count);
        Assert.Equal("claude-fast", r.DefaultPresetId);
    }

    [Fact]
    public void Resolve_Null_FallsBackToDefault()
    {
        var r = new LlmGatewayResolver(TwoPreset(),
            [new CountingFactory("anthropic", () => new FakeGateway()), new CountingFactory("gemini", () => new FakeGateway())]);
        var resolved = r.Resolve(null);
        Assert.Equal("claude-fast", resolved.PresetId);
        Assert.Equal("claude-sonnet-4-6", resolved.ModelId);
        Assert.Equal("anthropic", resolved.Provider);
    }

    [Fact]
    public void Resolve_UnknownId_FallsBackToDefault()
    {
        var r = new LlmGatewayResolver(TwoPreset(),
            [new CountingFactory("anthropic", () => new FakeGateway()), new CountingFactory("gemini", () => new FakeGateway())]);
        Assert.Equal("claude-fast", r.Resolve("does-not-exist").PresetId);
    }

    [Fact]
    public void Resolve_RoutesToCorrectProvider()
    {
        var r = new LlmGatewayResolver(TwoPreset(),
            [new CountingFactory("anthropic", () => new FakeGateway()), new CountingFactory("gemini", () => new FakeGateway())]);
        Assert.Equal("gemini", r.Resolve("gemini-flash").Provider);
        Assert.Equal("gemini-2.0-flash", r.Resolve("gemini-flash").ModelId);
    }

    [Fact]
    public void ProviderGateway_IsBuiltLazily_OnlyWhenResolved()
    {
        var anthropic = new CountingFactory("anthropic", () => new FakeGateway());
        var gemini = new CountingFactory("gemini", () => new FakeGateway());
        var r = new LlmGatewayResolver(TwoPreset(), [anthropic, gemini]);

        // No resolve yet → nothing built.
        Assert.Equal(0, anthropic.Built);
        Assert.Equal(0, gemini.Built);

        r.Resolve("claude-fast");
        Assert.Equal(1, anthropic.Built);
        Assert.Equal(0, gemini.Built); // gemini never referenced → never built

        r.Resolve("claude-fast"); // cached — not rebuilt
        Assert.Equal(1, anthropic.Built);
    }

    [Fact]
    public void Resolve_ProviderWithNoKey_ThrowsClearConfigurationException()
    {
        var r = new LlmGatewayResolver(TwoPreset(),
        [
            new CountingFactory("anthropic", () => new FakeGateway()),
            new CountingFactory("gemini", () => throw new ConfigurationException("No Gemini API key configured.")),
        ]);

        var ex = Assert.Throws<ConfigurationException>(() => r.Resolve("gemini-flash"));
        Assert.Contains("Gemini API key", ex.Message);
    }

    [Fact]
    public void BackCompat_SynthesizesOnePreset_FromLegacyProviderModel()
    {
        var opts = Options.Create(new LlmOptions { Provider = "anthropic", ModelId = "claude-sonnet-4-6" });
        var r = new LlmGatewayResolver(opts, [new CountingFactory("anthropic", () => new FakeGateway())]);
        Assert.Single(r.Presets);
        Assert.Equal("claude-sonnet-4-6", r.Resolve(null).ModelId);
    }
}
