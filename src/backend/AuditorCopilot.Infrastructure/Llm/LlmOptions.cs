namespace AuditorCopilot.Infrastructure.Llm;

public sealed class LlmOptions
{
    public string Provider { get; set; } = "anthropic";
    public string ModelId { get; set; } = "claude-sonnet-4-6";
    public int TimeoutSeconds { get; set; } = 60;
    /// <summary>Max backoff retries on transient LLM errors (429/503/5xx) before failing.</summary>
    public int MaxRateLimitRetries { get; set; } = 4;
    public Dictionary<string, ModelPricing> Pricing { get; set; } = new();
}

public sealed class ModelPricing
{
    /// <summary>Cost per 1M input tokens in USD.</summary>
    public decimal InputPer1M { get; set; }
    /// <summary>Cost per 1M output tokens in USD.</summary>
    public decimal OutputPer1M { get; set; }
}
