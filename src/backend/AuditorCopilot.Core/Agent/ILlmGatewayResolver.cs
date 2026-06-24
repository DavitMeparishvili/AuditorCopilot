namespace AuditorCopilot.Core.Agent;

/// <summary>
/// The Phase 5 gateway seam (D61, §6.7). Resolves a request's <c>presetId</c> to a concrete gateway +
/// model + settings so multiple providers serve requests in one session. <see cref="AgentRunner"/>
/// depends on this instead of a single <see cref="ILlmGateway"/> and resolves <b>once</b> at run start,
/// so an in-flight run finishes on its starting preset. Adding a provider stays a config +
/// Infrastructure change — Core is untouched.
/// </summary>
public interface ILlmGatewayResolver
{
    /// <summary>The configured presets (for <c>GET /api/models</c>); never exposes keys/endpoints.</summary>
    IReadOnlyList<ModelPreset> Presets { get; }

    /// <summary>The fallback preset id used when a request omits or names an unknown preset.</summary>
    string DefaultPresetId { get; }

    /// <summary>
    /// Resolve a preset to its gateway. A null/unknown id falls back to the default preset. Throws a
    /// clear <see cref="Core.Models.ConfigurationException"/> (not a 500) if the resolved preset's
    /// provider has no usable key.
    /// </summary>
    ResolvedGateway Resolve(string? presetId);
}

/// <summary>The concrete gateway + model + settings + preset id chosen for a run.</summary>
public sealed record ResolvedGateway(ILlmGateway Gateway, string ModelId, LlmRequestSettings Settings, string PresetId, string Provider);
