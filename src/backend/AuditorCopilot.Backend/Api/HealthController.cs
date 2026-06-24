using AuditorCopilot.Backend.Services;
using AuditorCopilot.Core.Agent;
using AuditorCopilot.Infrastructure.Audit;
using Microsoft.AspNetCore.Mvc;

namespace AuditorCopilot.Backend.Api;

[ApiController]
public sealed class HealthController(
    AuditStore auditStore,
    ILlmGatewayResolver resolver,
    LlmHealthService llmHealth,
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
            llmOk = await resolver.Resolve(null).Gateway.IsReachableAsync(probe.Token);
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

    /// <summary>
    /// <c>GET /api/health/llm</c> (§4.8, D6A): the proactive probe's latest state. Backs the add-in AI
    /// dot and is also pushed via the <c>llmStatus</c> SignalR event on transition.
    /// </summary>
    [HttpGet("/api/health/llm")]
    public IActionResult LlmHealth() => Ok(new
    {
        online = llmHealth.Online,
        lastCheckedUtc = llmHealth.LastCheckedUtc,
    });
}
