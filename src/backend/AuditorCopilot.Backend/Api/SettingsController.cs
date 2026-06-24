using AuditorCopilot.Core.Agent;
using AuditorCopilot.Core.Security;
using AuditorCopilot.Infrastructure.Security;
using Microsoft.AspNetCore.Mvc;

namespace AuditorCopilot.Backend.Api;

/// <summary>
/// BYO-key custody endpoints (§4.6, D67). The key is write-only: <c>PUT</c> stores it in the OS
/// credential store and returns only <c>{ provider, configured: true }</c> — it is never echoed.
/// <c>GET …/llm-key-status</c> returns booleans; <c>DELETE</c> clears it.
/// </summary>
[ApiController]
[Route("api/settings")]
public sealed class SettingsController(ISecretStore secretStore, ILlmGatewayResolver resolver) : ControllerBase
{
    IEnumerable<string> KnownProviders() =>
        resolver.Presets.Select(p => p.Provider).Distinct(StringComparer.OrdinalIgnoreCase);

    [HttpPut("llm-key")]
    public IActionResult SetKey([FromBody] SetLlmKeyRequest req)
    {
        if (string.IsNullOrWhiteSpace(req.Provider) || string.IsNullOrWhiteSpace(req.ApiKey))
            return BadRequest(new { error = new { code = "VALIDATION", message = "provider and apiKey are required" } });

        secretStore.Set(SecretStoreFactory.KeyFor(req.Provider.Trim()), req.ApiKey.Trim());
        // Never echo the key.
        return Ok(new { provider = req.Provider.Trim(), configured = true });
    }

    [HttpGet("llm-key-status")]
    public IActionResult Status()
    {
        var providers = KnownProviders()
            .Select(p => new
            {
                provider = p,
                configured = !string.IsNullOrWhiteSpace(secretStore.Get(SecretStoreFactory.KeyFor(p))),
            })
            .ToList();
        return Ok(new { providers });
    }

    [HttpDelete("llm-key")]
    public IActionResult DeleteKey([FromQuery] string provider)
    {
        if (string.IsNullOrWhiteSpace(provider))
            return BadRequest(new { error = new { code = "VALIDATION", message = "provider is required" } });
        secretStore.Delete(SecretStoreFactory.KeyFor(provider.Trim()));
        return Ok(new { provider = provider.Trim(), configured = false });
    }
}

public sealed class SetLlmKeyRequest
{
    public string Provider { get; set; } = "";
    public string ApiKey { get; set; } = "";
}
