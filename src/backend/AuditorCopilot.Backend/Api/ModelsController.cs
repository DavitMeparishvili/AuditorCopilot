using AuditorCopilot.Core.Agent;
using Microsoft.AspNetCore.Mvc;

namespace AuditorCopilot.Backend.Api;

/// <summary>
/// <c>GET /api/models</c> (§4.10): the configured presets + default id, from the resolver. <b>Never</b>
/// returns keys or endpoints — id/displayName/provider/modelId only.
/// </summary>
[ApiController]
[Route("api/models")]
public sealed class ModelsController(ILlmGatewayResolver resolver) : ControllerBase
{
    [HttpGet]
    public IActionResult Get() => Ok(new
    {
        presets = resolver.Presets.Select(p => new
        {
            id = p.Id,
            displayName = p.DisplayName,
            provider = p.Provider,
            modelId = p.ModelId,
        }),
        defaultPresetId = resolver.DefaultPresetId,
    });
}
