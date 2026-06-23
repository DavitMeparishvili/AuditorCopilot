using AuditorCopilot.Backend.Hubs;
using AuditorCopilot.Core.LetterGeneration;
using AuditorCopilot.Infrastructure.Files;
using AuditorCopilot.Infrastructure.Rag;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.SignalR;

namespace AuditorCopilot.Backend.Api;

[ApiController]
[Route("api/files")]
public sealed class FilesController(
    SourceFileRegistry registry,
    EmbeddingJobStore jobStore,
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
            record = registry.Register(req.FilePath, req.Kind ?? "other", req.Tier ?? "engagement");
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
            return BadRequest(Error("VALIDATION", ex.Message));
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Failed to register file {Path}", req.FilePath);
            return BadRequest(Error("VALIDATION", "Could not inspect file: " + ex.Message));
        }

        var dto = Dto(record);
        await hub.Clients.All.SendAsync(SessionHubEvents.FileRegistered, new { file = dto });
        // Phase 4: a registered document also gets an initial indexingStatus (queued or not_indexable).
        if (string.Equals(record.Kind, "document", StringComparison.OrdinalIgnoreCase))
            await hub.Clients.All.SendAsync(SessionHubEvents.IndexingStatus,
                new { fileId = record.Id, status = record.IndexStatus, chunkCount = (int?)null, error = (string?)null });
        return Ok(dto);
    }

    [HttpGet]
    public IActionResult List()
    {
        var files = registry.List().Select(Dto).ToList();
        return Ok(new { files });
    }

    /// <summary>POST /api/files/{id}/reindex — re-enqueue a document after a change / staleness (§4.9).
    /// The worker delete-then-inserts. 404 if unknown; 400 if not a document.</summary>
    [HttpPost("{id}/reindex")]
    public async Task<IActionResult> Reindex(string id)
    {
        var file = registry.Get(id);
        if (file is null)
            return NotFound(Error("NOT_FOUND", "No registered file with that id"));
        if (!string.Equals(file.Kind, "document", StringComparison.OrdinalIgnoreCase))
            return BadRequest(Error("VALIDATION", "Only document files can be reindexed"));
        if (!file.HasTextLayer)
            return BadRequest(Error("VALIDATION", "File has no extractable text layer (scanned/image PDF)"));

        jobStore.Enqueue(id, file.Tier);
        await hub.Clients.All.SendAsync(SessionHubEvents.IndexingStatus,
            new { fileId = id, status = "queued", chunkCount = (int?)null, error = (string?)null });
        return Accepted(new { file_id = id, status = "queued" });
    }

    [HttpDelete("{id}")]
    public async Task<IActionResult> Remove(string id)
    {
        if (!registry.Remove(id))
            return NotFound(Error("NOT_FOUND", "No registered file with that id"));
        await hub.Clients.All.SendAsync(SessionHubEvents.FileRemoved, new { id });
        return NoContent();
    }

    // ── Phase 3.5: bindings endpoints ────────────────────────────────────────────

    /// <summary>GET /api/files/{id}/bindings — returns the template's TemplateBindingSet.</summary>
    [HttpGet("{id}/bindings")]
    public IActionResult GetBindings(string id)
    {
        var bindings = registry.GetBindings(id);
        if (bindings is null)
        {
            // Distinguish "not found" from "not a template".
            var file = registry.Get(id);
            if (file is null)
                return NotFound(Error("NOT_FOUND", "No registered file with that id"));
            return BadRequest(Error("VALIDATION", $"File '{id}' is not a template"));
        }
        return Ok(BindingsDto(bindings));
    }

    /// <summary>
    /// PUT /api/files/{id}/bindings — replace bindings.
    /// Validates every field name is a live placeholder; appends audit entry (D47).
    /// </summary>
    [HttpPut("{id}/bindings")]
    public IActionResult PutBindings(string id, [FromBody] BindingsRequest req)
    {
        if (req is null)
            return BadRequest(Error("VALIDATION", "Request body is required"));

        // Reconstruct TemplateBindingSet from the request DTO.
        var fields = (req.Fields ?? []).Select(f => new TemplateBinding(
            f.Name ?? "",
            ParseSource(f.Source),
            f.Ref,
            f.Value,
            f.OffsetDays,
            f.Format,
            f.AskPrompt)).ToList();

        DataSourceBinding? dataSource = null;
        if (req.DataSource is not null && !string.IsNullOrWhiteSpace(req.DataSource.FileId))
            dataSource = new DataSourceBinding(req.DataSource.FileId, req.DataSource.Filter);

        var bindingSet = new TemplateBindingSet(fields, dataSource);

        // Validate field names are non-empty before hitting the registry.
        var blank = fields.Where(f => string.IsNullOrWhiteSpace(f.Name)).ToList();
        if (blank.Count > 0)
            return BadRequest(Error("VALIDATION", "All binding fields must have a non-empty name"));

        var userId = HttpContext.Items["UserId"] as string ?? "unknown";

        try
        {
            registry.SetBindings(id, bindingSet, userId);
        }
        catch (KeyNotFoundException)
        {
            return NotFound(Error("NOT_FOUND", "No registered file with that id"));
        }
        catch (InvalidOperationException ex)
        {
            return BadRequest(Error("VALIDATION", ex.Message));
        }
        catch (ArgumentException ex)
        {
            return BadRequest(Error("VALIDATION", ex.Message));
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Failed to update bindings for {Id}", id);
            return StatusCode(500, Error("SERVER_ERROR", "Could not update bindings: " + ex.Message));
        }

        return Ok(BindingsDto(bindingSet));
    }

    // ── DTOs ──────────────────────────────────────────────────────────────────────

    static object Dto(SourceFileRecord r) => new
    {
        id = r.Id,
        file_name = r.FileName,
        file_path = r.FilePath,
        file_hash = r.FileHash,
        kind = r.Kind,
        tier = r.Tier,                                         // Phase 4 (§4.1)
        index_status = r.IndexStatus,                          // Phase 4 (§4.1): documents only
        has_text_layer = r.HasTextLayer,
        is_stale = r.IsStale,
        row_count = r.RowCount,
        schema_columns = r.SchemaColumns.Select(c => new { name = c.Name, type = c.DuckDbType }).ToList(),
        added_at = r.AddedAt,
    };

    static object BindingsDto(TemplateBindingSet b) => new
    {
        schema_version = 2,
        fields = b.Fields.Select(f => new
        {
            name       = f.Name,
            source     = f.Source.ToString().ToLowerInvariant(),
            @ref       = f.Ref,
            value      = f.Value,
            offsetDays = f.OffsetDays,
            format     = f.Format,
            askPrompt  = f.AskPrompt,
        }).ToList(),
        data_source = b.DataSource is not null ? new
        {
            file_id = b.DataSource.FileId,
            filter  = b.DataSource.Filter,
        } : null,
    };

    static BindingSource ParseSource(string? s) => s?.ToLowerInvariant() switch
    {
        "column" => BindingSource.Column,
        "const"  => BindingSource.Const,
        "today"  => BindingSource.Today,
        "ask"    => BindingSource.Ask,
        _        => BindingSource.Unbound,
    };

    static object Error(string code, string message) => new { error = new { code, message } };
}

public sealed class RegisterFileRequest
{
    public string FilePath { get; set; } = "";
    public string? Kind { get; set; }
    public string? Tier { get; set; }   // Phase 4 (§4.1): engagement | global (documents only)
}

public sealed class BindingFieldRequest
{
    public string? Name { get; set; }
    public string? Source { get; set; }
    public string? Ref { get; set; }
    public string? Value { get; set; }
    public int? OffsetDays { get; set; }
    public string? Format { get; set; }
    public string? AskPrompt { get; set; }
}

public sealed class DataSourceRequest
{
    public string? FileId { get; set; }
    public string? Filter { get; set; }
}

public sealed class BindingsRequest
{
    public List<BindingFieldRequest>? Fields { get; set; }
    public DataSourceRequest? DataSource { get; set; }
}
