using AuditorCopilot.Backend.Hubs;
using AuditorCopilot.Core.Agent;
using AuditorCopilot.Core.Models;
using Microsoft.AspNetCore.SignalR;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using AuditorCopilot.Infrastructure.Llm;

namespace AuditorCopilot.Backend.Services;

/// <summary>
/// Proactive offline probe (D6A, §4.8). Periodically probes the resolved default preset's gateway with
/// the cheapest reachability call; on a state transition it broadcasts <c>llmStatus { online }</c> over
/// SignalR and updates the value served by <c>GET /api/health/llm</c>. Registered as a singleton + an
/// IHostedService so the controller can read the latest state. <c>Llm:HealthProbeSeconds = 0</c> disables
/// proactive probing (the controller still reports the last known/probed state).
/// </summary>
public sealed class LlmHealthService(
    ILlmGatewayResolver resolver,
    IHubContext<SessionHub> hub,
    IOptions<LlmOptions> options,
    ILogger<LlmHealthService> logger) : BackgroundService
{
    readonly int _probeSeconds = options.Value.HealthProbeSeconds;
    int _online = -1; // -1 = unknown, 0 = offline, 1 = online
    long _lastCheckedTicks;

    public bool Online => Volatile.Read(ref _online) == 1;
    public DateTime LastCheckedUtc => new(Interlocked.Read(ref _lastCheckedTicks), DateTimeKind.Utc);

    /// <summary>Probe once; returns the current online state and broadcasts on transition.</summary>
    public async Task<bool> ProbeOnceAsync(CancellationToken ct)
    {
        bool reachable;
        try
        {
            var gateway = resolver.Resolve(null).Gateway;
            using var probe = CancellationTokenSource.CreateLinkedTokenSource(ct);
            probe.CancelAfter(TimeSpan.FromSeconds(5));
            reachable = await gateway.IsReachableAsync(probe.Token);
        }
        catch (ConfigurationException)
        {
            // No key configured yet → treat as offline (a setup state), don't crash the probe.
            reachable = false;
        }
        catch
        {
            reachable = false;
        }

        Interlocked.Exchange(ref _lastCheckedTicks, DateTime.UtcNow.Ticks);

        var newVal = reachable ? 1 : 0;
        var prev = Interlocked.Exchange(ref _online, newVal);
        if (prev != newVal)
            await hub.Clients.All.SendAsync("llmStatus", new { online = reachable }, ct);

        return reachable;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (_probeSeconds <= 0)
        {
            logger.LogInformation("LLM health probe disabled (Llm:HealthProbeSeconds=0)");
            return;
        }

        // Initial probe shortly after startup, then on the configured cadence.
        while (!stoppingToken.IsCancellationRequested)
        {
            try { await ProbeOnceAsync(stoppingToken); }
            catch (OperationCanceledException) { break; }
            catch (Exception ex) { logger.LogWarning(ex, "LLM health probe failed"); }

            try { await Task.Delay(TimeSpan.FromSeconds(_probeSeconds), stoppingToken); }
            catch (OperationCanceledException) { break; }
        }
    }
}
