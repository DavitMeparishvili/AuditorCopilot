using AuditorCopilot.Infrastructure.Rag;
using Microsoft.AspNetCore.Mvc;

namespace AuditorCopilot.Backend.Api;

/// <summary>
/// Phase 4 (§4.9): read-only view of the indexing queue for the status dots. There is deliberately NO
/// retrieval/answer endpoint — retrieval happens only inside an agent run via search_documents /
/// answer_question, keeping the index reachable only through the guarded tool path (D59).
/// </summary>
[ApiController]
[Route("api/index")]
public sealed class IndexController(EmbeddingJobStore jobStore) : ControllerBase
{
    [HttpGet("jobs")]
    public IActionResult Jobs()
    {
        var jobs = jobStore.ListJobs().Select(j => new
        {
            file_id = j.FileId,
            file_name = j.FileName,
            tier = j.Tier,
            status = j.Status,
            error = j.Error,
            chunk_count = j.ChunkCount,
            enqueued_at = j.EnqueuedAt,
            finished_at = j.FinishedAt,
        }).ToList();
        return Ok(new { jobs });
    }
}
