namespace AuditorCopilot.Core.Agent;

/// <summary>
/// Optional per-preset request knobs resolved alongside the gateway (§4.1). Carried through the
/// resolver so a preset can express e.g. a reasoning-effort hint without coupling Core to a provider.
/// </summary>
public sealed record LlmRequestSettings(string? ReasoningEffort = null)
{
    public static LlmRequestSettings Default => new();
}
