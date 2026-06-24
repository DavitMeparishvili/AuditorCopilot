namespace AuditorCopilot.Core.Agent;

/// <summary>
/// A user-selectable model preset (D60, §6.2): provider + concrete model id + optional per-preset
/// settings. Presets are config (<c>Llm:Presets[]</c>); selection is per-request (<c>presetId</c>),
/// and the in-flight run finishes on the preset it started with. The audit log records the concrete
/// <c>provider/modelId</c>. Settable properties so it binds from configuration.
/// </summary>
public sealed class ModelPreset
{
    /// <summary>Stable key, e.g. "claude-sonnet-fast".</summary>
    public string Id { get; set; } = "";
    /// <summary>Human label shown in the dropdown, e.g. "Claude Sonnet (fast)".</summary>
    public string DisplayName { get; set; } = "";
    /// <summary>"anthropic" | "gemini" (future: "tenant").</summary>
    public string Provider { get; set; } = "";
    /// <summary>Concrete model id, e.g. "claude-sonnet-4-6".</summary>
    public string ModelId { get; set; } = "";
    /// <summary>Optional per-preset reasoning-effort knob.</summary>
    public string? ReasoningEffort { get; set; }
    /// <summary>Optional endpoint override (future BYO-tenant).</summary>
    public string? Endpoint { get; set; }
}
