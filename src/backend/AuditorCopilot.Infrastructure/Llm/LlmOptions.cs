using AuditorCopilot.Core.Agent;

namespace AuditorCopilot.Infrastructure.Llm;

public sealed class LlmOptions
{
    public string Provider { get; set; } = "anthropic";
    public string ModelId { get; set; } = "claude-sonnet-4-6";
    public int TimeoutSeconds { get; set; } = 60;
    /// <summary>Max backoff retries on transient LLM errors (429/503/5xx) before failing.</summary>
    public int MaxRateLimitRetries { get; set; } = 4;
    public Dictionary<string, ModelPricing> Pricing { get; set; } = new();

    // ── Phase 5 (§4.12, D60) ──────────────────────────────────────────────────
    /// <summary>
    /// Selectable model presets (D60). Empty → a single preset is synthesized from the legacy
    /// <see cref="Provider"/>/<see cref="ModelId"/> for back-compat (see <see cref="EnsureBackCompatPresets"/>).
    /// </summary>
    public List<ModelPreset> Presets { get; set; } = new();

    /// <summary>The fallback preset id; defaults to the first preset's id when unset.</summary>
    public string? DefaultPresetId { get; set; }

    /// <summary>Offline health-probe cadence in seconds (D6A); 0 disables proactive probing.</summary>
    public int HealthProbeSeconds { get; set; } = 30;

    /// <summary>
    /// Back-compat synthesis (§4.12): if no presets are configured, derive one from the legacy
    /// provider/model so existing single-provider deployments work unchanged. Also defaults
    /// <see cref="DefaultPresetId"/> to the first preset. Idempotent.
    /// </summary>
    public void EnsureBackCompatPresets()
    {
        if (Presets.Count == 0)
        {
            Presets.Add(new ModelPreset
            {
                Id = $"{Provider}-default",
                DisplayName = $"{Provider} ({ModelId})",
                Provider = Provider,
                ModelId = ModelId,
            });
        }
        if (string.IsNullOrWhiteSpace(DefaultPresetId))
            DefaultPresetId = Presets[0].Id;
    }
}

public sealed class ModelPricing
{
    /// <summary>Cost per 1M input tokens in USD.</summary>
    public decimal InputPer1M { get; set; }
    /// <summary>Cost per 1M output tokens in USD.</summary>
    public decimal OutputPer1M { get; set; }
}
