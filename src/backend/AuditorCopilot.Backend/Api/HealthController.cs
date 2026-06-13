using AuditorCopilot.Core.Agent;
using AuditorCopilot.Infrastructure.Audit;
using Microsoft.AspNetCore.Mvc;

namespace AuditorCopilot.Backend.Api;

[ApiController]
public sealed class HealthController(
    AuditStore auditStore,
    ILlmGateway llmGateway,
    ILogger<HealthController> logger) : ControllerBase
{
    [HttpGet("/healthz")]
    public async Task<IActionResult> Health(CancellationToken ct)
    {
        var chainOk = auditStore.VerifyChain();
        bool llmOk;
        try
        {
            using var probe = CancellationTokenSource.CreateLinkedTokenSource(ct);
            probe.CancelAfter(TimeSpan.FromSeconds(5));
            llmOk = await llmGateway.IsReachableAsync(probe.Token);
        }
        catch
        {
            llmOk = false;
        }

        var status = chainOk && llmOk ? "ok" : "degraded";
        var result = new
        {
            status,
            llm = llmOk ? "online" : "offline",
            auditChain = chainOk ? "verified" : "BROKEN",
            version = typeof(HealthController).Assembly.GetName().Version?.ToString() ?? "dev"
        };

        return chainOk ? Ok(result) : StatusCode(503, result);
    }
}
