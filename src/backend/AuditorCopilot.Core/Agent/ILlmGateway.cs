using AuditorCopilot.Core.Models;

namespace AuditorCopilot.Core.Agent;

public interface ILlmGateway
{
    Task<LlmTurnResult> CompleteAsync(LlmRequest request, CancellationToken ct);
    Task<bool> IsReachableAsync(CancellationToken ct);
}
