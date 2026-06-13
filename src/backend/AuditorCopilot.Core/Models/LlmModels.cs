namespace AuditorCopilot.Core.Models;

public sealed record LlmMessage(string Role, string Content);

public sealed record ToolDefinition(string Name, string Description, string InputSchemaJson);

public sealed record ToolCall(string Id, string ToolName, string ArgumentsJson);

public sealed record TokenUsage(int PromptTokens, int CompletionTokens, decimal EstimatedCostUsd)
{
    public static TokenUsage Zero => new(0, 0, 0m);
    public static TokenUsage operator +(TokenUsage a, TokenUsage b) =>
        new(a.PromptTokens + b.PromptTokens, a.CompletionTokens + b.CompletionTokens, a.EstimatedCostUsd + b.EstimatedCostUsd);
}

public sealed record LlmRequest(
    string SystemPrompt,
    IReadOnlyList<LlmMessage> Messages,
    IReadOnlyList<ToolDefinition> Tools,
    string ModelId);

public sealed record LlmTurnResult(
    IReadOnlyList<ToolCall> ToolCalls,
    string? Text,
    TokenUsage Usage);
