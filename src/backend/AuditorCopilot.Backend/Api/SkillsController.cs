using AuditorCopilot.Core.Skills;
using Microsoft.AspNetCore.Mvc;

namespace AuditorCopilot.Backend.Api;

/// <summary>
/// <c>GET /api/skills</c> (§4.10): skill metadata only (id/name/description/scope) — progressive
/// disclosure (D64). Full instructions never leave the backend through this route.
/// </summary>
[ApiController]
[Route("api/skills")]
public sealed class SkillsController(ISkillRegistry registry) : ControllerBase
{
    [HttpGet]
    public IActionResult Get() => Ok(new
    {
        skills = registry.ListMetadata().Select(s => new
        {
            id = s.Id,
            name = s.Name,
            description = s.Description,
            scope = s.Scope,
        }),
    });
}
