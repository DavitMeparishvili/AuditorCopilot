using AuditorCopilot.Backend.Services;
using Microsoft.AspNetCore.Mvc;

namespace AuditorCopilot.Backend.Api;

/// <summary>
/// Phase 6 (§4.6, D7A). The single genuinely new backend surface for the hub: list / register /
/// switch the active engagement. All routes go through the existing <c>SecurityMiddleware</c>
/// (token + Origin + Host) — no exemptions. Switching is rejected while a run is active.
/// </summary>
[ApiController]
[Route("api/engagements")]
public sealed class EngagementsController(ActiveEngagementService engagements) : ControllerBase
{
    static object Wire(ActiveEngagementService.EngagementRecord r) =>
        new { id = r.Id, name = r.Name, rootPath = r.RootPath };

    [HttpGet]
    public IActionResult List()
    {
        var (active, all) = engagements.List();
        return Ok(new { active = active.Id, engagements = all.Select(Wire).ToList() });
    }

    [HttpPost]
    public IActionResult Register([FromBody] RegisterEngagementRequest req)
    {
        if (string.IsNullOrWhiteSpace(req.RootPath))
            return BadRequest(new { error = new { code = "VALIDATION", message = "rootPath is required" } });
        try
        {
            var rec = engagements.Register(req.Name ?? "", req.RootPath);
            return Ok(Wire(rec));
        }
        catch (DirectoryNotFoundException ex)
        {
            return BadRequest(new { error = new { code = "NOT_READABLE", message = ex.Message } });
        }
    }

    [HttpPut("active")]
    public IActionResult SetActive([FromBody] SetActiveEngagementRequest req)
    {
        if (string.IsNullOrWhiteSpace(req.Id))
            return BadRequest(new { error = new { code = "VALIDATION", message = "id is required" } });

        var result = engagements.SetActive(req.Id);
        if (result.Ok)
        {
            var (active, _) = engagements.List();
            return Ok(new { active = active.Id, rootPath = active.RootPath });
        }
        return result.Code switch
        {
            "NOT_FOUND" => NotFound(new { error = new { code = result.Code, message = result.Message } }),
            "RUN_ACTIVE" => Conflict(new { error = new { code = result.Code, message = result.Message } }),
            _ => BadRequest(new { error = new { code = result.Code, message = result.Message } }),
        };
    }
}

public sealed class RegisterEngagementRequest
{
    public string? Name { get; set; }
    public string RootPath { get; set; } = "";
}

public sealed class SetActiveEngagementRequest
{
    public string Id { get; set; } = "";
}
