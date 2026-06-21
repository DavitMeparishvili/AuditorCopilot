using AuditorCopilot.Infrastructure.Letters;
using Microsoft.AspNetCore.Mvc;

namespace AuditorCopilot.Backend.Api;

/// <summary>
/// Read-only API for generated confirmation-letter documents (§4.6, D40).
/// Generation is initiated only via <c>POST /api/audit/chat</c> — this controller lists and serves.
/// Does not hold the run-lock.
/// </summary>
[ApiController]
[Route("api/letters")]
public sealed class LettersController(GeneratedDocumentStore store) : ControllerBase
{
    /// <summary>
    /// Lists generated documents for a specific run, or all documents (newest first) when
    /// <paramref name="runId"/> is omitted.
    /// </summary>
    [HttpGet("documents")]
    public IActionResult GetDocuments([FromQuery] string? run_id)
    {
        if (run_id is not null)
        {
            // 404 when the run_id is provided but has no documents (run not found / no letters).
            var docs = store.GetByRunId(run_id);
            if (docs.Count == 0)
                return NotFound(Error("NOT_FOUND", $"No documents found for run_id '{run_id}'"));

            return Ok(new { documents = MapDocuments(docs) });
        }

        return Ok(new { documents = MapDocuments(store.GetAll()) });
    }

    /// <summary>Returns the raw .docx bytes for an existing document (for preview).</summary>
    [HttpGet("documents/{docId}/content")]
    public IActionResult GetContent(string docId)
    {
        var doc = store.GetById(docId);
        if (doc is null)
            return NotFound(Error("NOT_FOUND", $"Document '{docId}' not found"));

        if (!System.IO.File.Exists(doc.OutputPath))
            return NotFound(Error("NOT_FOUND", "Generated file no longer exists on disk"));

        var bytes = System.IO.File.ReadAllBytes(doc.OutputPath);
        var fileName = Path.GetFileName(doc.OutputPath);
        return File(bytes,
            "application/vnd.openxmlformats-officedocument.wordprocessingml.document",
            fileName);
    }

    static IEnumerable<object> MapDocuments(IEnumerable<GeneratedDocument> docs) =>
        docs.Select(d => new
        {
            id            = d.Id,
            run_id        = d.RunId,
            seq           = d.Seq,
            account_name  = d.AccountName,
            balance       = d.Balance,
            output_path   = d.OutputPath,
            file_hash     = d.FileHash,
            generated_at  = d.GeneratedAt,
        });

    static object Error(string code, string message) => new { error = new { code, message } };
}
