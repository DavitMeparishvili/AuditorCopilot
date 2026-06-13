using System.Text.Json;
using Anthropic;
using AuditorCopilot.Core.Agent;
using AuditorCopilot.Core.Models;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace AuditorCopilot.Infrastructure.Llm;

public sealed class AnthropicLlmGateway(
    IAnthropicClient anthropicClient,
    IOptions<LlmOptions> options,
    ILogger<AnthropicLlmGateway> logger) : ILlmGateway
{
    readonly LlmOptions _options = options.Value;

    static readonly JsonElement EmptyObjectSchema =
        JsonDocument.Parse("""{"type":"object","properties":{}}""").RootElement;

    public async Task<LlmTurnResult> CompleteAsync(LlmRequest request, CancellationToken ct)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(_options.TimeoutSeconds));

        const int maxRetries = 1;
        for (var attempt = 0; attempt <= maxRetries; attempt++)
        {
            try
            {
                return await CallAsync(request, timeout.Token);
            }
            catch (LlmUnreachableException) when (attempt < maxRetries)
            {
                logger.LogWarning("LLM call failed (attempt {A}), retrying...", attempt + 1);
                await Task.Delay(500, ct);
            }
        }

        throw new LlmUnreachableException("LLM unreachable after retries");
    }

    async Task<LlmTurnResult> CallAsync(LlmRequest request, CancellationToken ct)
    {
        try
        {
            var chatClient = anthropicClient.AsIChatClient(request.ModelId);

            var messages = new List<ChatMessage>
            {
                new(ChatRole.System, request.SystemPrompt)
            };
            foreach (var m in request.Messages)
            {
                var role = m.Role == "user" ? ChatRole.User : ChatRole.Assistant;
                messages.Add(new ChatMessage(role, m.Content));
            }

            List<AITool>? tools = null;
            if (request.Tools.Count > 0)
            {
                tools = request.Tools.Select(t =>
                {
                    JsonElement schema;
                    try { schema = JsonDocument.Parse(t.InputSchemaJson).RootElement; }
                    catch { schema = EmptyObjectSchema; }
                    return (AITool)AIFunctionFactory.CreateDeclaration(t.Name, t.Description, schema);
                }).ToList();
            }

            var chatOptions = new ChatOptions
            {
                ModelId = request.ModelId,
                MaxOutputTokens = 4096,
                Tools = tools
            };

            var response = await chatClient.GetResponseAsync(messages, chatOptions, ct);

            var toolCalls = new List<ToolCall>();
            string? text = null;

            foreach (var msg in response.Messages)
            {
                foreach (var content in msg.Contents)
                {
                    switch (content)
                    {
                        case FunctionCallContent fcc:
                            toolCalls.Add(new ToolCall(
                                fcc.CallId ?? Guid.NewGuid().ToString(),
                                fcc.Name,
                                fcc.Arguments != null
                                    ? JsonSerializer.Serialize(fcc.Arguments)
                                    : "{}"));
                            break;
                        case TextContent tc when !string.IsNullOrEmpty(tc.Text):
                            text = tc.Text;
                            break;
                    }
                }
            }

            var usage = response.Usage != null
                ? ComputeUsage(request.ModelId,
                    (int)(response.Usage.InputTokenCount ?? 0),
                    (int)(response.Usage.OutputTokenCount ?? 0))
                : TokenUsage.Zero;

            return new LlmTurnResult(toolCalls, text, usage);
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex)
        {
            logger.LogError(ex, "Anthropic API call failed");
            throw new LlmUnreachableException($"Anthropic API error: {ex.Message}", ex);
        }
    }

    public async Task<bool> IsReachableAsync(CancellationToken ct)
    {
        try
        {
            var chatClient = anthropicClient.AsIChatClient(_options.ModelId);
            using var probe = CancellationTokenSource.CreateLinkedTokenSource(ct);
            probe.CancelAfter(TimeSpan.FromSeconds(5));
            await chatClient.GetResponseAsync(
                [new ChatMessage(ChatRole.User, "hi")],
                new ChatOptions { MaxOutputTokens = 1 },
                probe.Token);
            return true;
        }
        catch { return false; }
    }

    TokenUsage ComputeUsage(string modelId, int input, int output)
    {
        decimal cost = 0;
        if (_options.Pricing.TryGetValue(modelId, out var pricing))
            cost = (input / 1_000_000m) * pricing.InputPer1M
                 + (output / 1_000_000m) * pricing.OutputPer1M;
        return new TokenUsage(input, output, cost);
    }
}
