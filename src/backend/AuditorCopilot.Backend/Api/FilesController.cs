using AuditorCopilot.Backend.Hubs;
using AuditorCopilot.Infrastructure.Files;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.SignalR;

namespace AuditorCopilot.Backend.Api;

[ApiController]
[Route("api/files")]
public sealed class FilesController(
    SourceFileRegistry registry,
    IHubContext<SessionHub> hub,
    ILogger<FilesController> logger) : ControllerBase
{
    [HttpPost]
    public async Task<IActionResult> Register([FromBody] RegisterFileRequest req)
    {
        if (req is null || string.IsNullOrWhiteSpace(req.FilePath))
            return BadRequest(Error("VALIDATION", "file_path is required"));

        SourceFileRecord record;
        try
        {
            record = registry.Register(req.FilePath, req.Kind ?? "other");
        }
        catch (UnauthorizedAccessException)
        {
            return BadRequest(Error("VALIDATION", "Path outside engagement root."));
        }
        catch (FileNotFoundException)
        {
            return BadRequest(Error("VALIDATION", "File not found."));
        }
        catch (ArgumentException ex)
        {
            return BadRequest(Error("VALIDATION", ex.Message));
        }
        catch (InvalidOperationException ex)
        {
            // capacity limit
            return BadRequest(Error("VALIDATION", ex.Message));
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Failed to register file {Path}", req.FilePath);
            return BadRequest(Error("VALIDATION", "Could not inspect file: " + ex.Message));
        }

        var dto = Dto(record);
        await hub.Clients.All.SendAsync(SessionHubEvents.FileRegistered, new { file = dto });
        return Ok(dto);
    }

    [HttpGet]
    public IActionResult List()
    {
        var files = registry.List().Select(Dto).ToList();
        return Ok(new { files });
    }

    [HttpDelete("{id}")]
    public async Task<IActionResult> Remove(string id)
    {
        if (!registry.Remove(id))
            return NotFound(Error("NOT_FOUND", "No registered file with that id"));
        await hub.Clients.All.SendAsync(SessionHubEvents.FileRemoved, new { id });
        return NoContent();
    }

    static object Dto(SourceFileRecord r) => new
    {
        id = r.Id,
        file_name = r.FileName,
        file_path = r.FilePath,
        file_hash = r.FileHash,
        kind = r.Kind,
        is_stale = r.IsStale,
        row_count = r.RowCount,
        schema_columns = r.SchemaColumns.Select(c => new { name = c.Name, type = c.DuckDbType }).ToList(),
        added_at = r.AddedAt,
    };

    static object Error(string code, string message) => new { error = new { code, message } };
}

public sealed class RegisterFileRequest
{
    public string FilePath { get; set; } = "";
    public string? Kind { get; set; }
}
