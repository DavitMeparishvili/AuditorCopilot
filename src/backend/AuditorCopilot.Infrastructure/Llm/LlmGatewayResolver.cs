using AuditorCopilot.Core.Agent;
using AuditorCopilot.Core.Models;
using Microsoft.Extensions.Options;

namespace AuditorCopilot.Infrastructure.Llm;

/// <summary>
/// The Phase 5 gateway resolver (D61, §4.1). Holds a <b>lazy</b> <see cref="ILlmGateway"/> per distinct
/// provider referenced by some preset; a provider's gateway is built on first use only, and only if its
/// key resolves. Both Anthropic and Gemini are reachable in one process. Adding a provider stays a
/// config + factory registration change — Core is untouched.
/// </summary>
public sealed class LlmGatewayResolver : ILlmGatewayResolver
{
    readonly IReadOnlyList<ModelPreset> _presets;
    readonly IReadOnlyDictionary<string, ModelPreset> _byId;
    readonly IReadOnlyDictionary<string, ILlmGatewayProviderFactory> _factories;
    readonly Dictionary<string, ILlmGateway> _built = new(StringComparer.OrdinalIgnoreCase);
    readonly object _lock = new();

    public LlmGatewayResolver(IOptions<LlmOptions> options, IEnumerable<ILlmGatewayProviderFactory> factories)
    {
        var opts = options.Value;
        opts.EnsureBackCompatPresets();
        _presets = opts.Presets;
        DefaultPresetId = opts.DefaultPresetId!;
        _byId = _presets.ToDictionary(p => p.Id, StringComparer.OrdinalIgnoreCase);
        _factories = factories
            .GroupBy(f => f.Provider, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);
    }

    public IReadOnlyList<ModelPreset> Presets => _presets;

    public string DefaultPresetId { get; }

    public ResolvedGateway Resolve(string? presetId)
    {
        // null/unknown → default preset (D60).
        ModelPreset? preset = null;
        if (!string.IsNullOrWhiteSpace(presetId))
            _byId.TryGetValue(presetId!, out preset);
        preset ??= _byId.TryGetValue(DefaultPresetId, out var def) ? def : _presets[0];

        var gateway = GetOrBuild(preset.Provider);
        var settings = new LlmRequestSettings(preset.ReasoningEffort);
        return new ResolvedGateway(gateway, preset.ModelId, settings, preset.Id, preset.Provider);
    }

    ILlmGateway GetOrBuild(string provider)
    {
        lock (_lock)
        {
            if (_built.TryGetValue(provider, out var existing))
                return existing;

            if (!_factories.TryGetValue(provider, out var factory))
                throw new ConfigurationException(
                    $"No LLM gateway is registered for provider '{provider}'. Check Llm:Presets and provider wiring.");

            var gateway = factory.Create(); // may throw ConfigurationException naming the missing credential
            _built[provider] = gateway;
            return gateway;
        }
    }
}
