using AuditorCopilot.Infrastructure.Audit;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Options;

namespace AuditorCopilot.Infrastructure.Rag;

/// <summary>An indexing-queue row (audit.db <c>embedding_jobs</c>, D55). <c>FileName</c> is joined from
/// <c>source_files</c> at read time for the status-dots API.</summary>
public sealed record EmbeddingJob(
    string Id,
    string FileId,
    string Tier,
    string Status,
    string? Error,
    string EnqueuedAt,
    string? StartedAt,
    string? FinishedAt,
    int? ChunkCount,
    string? FileName);

/// <summary>
/// CRUD over the <c>embedding_jobs</c> operational queue (D55, §4.8). The queue holds no document text
/// (safe per-user, may be lost on engagement delete); the chunks live in the engagement-scoped index DB
/// (D54). Mutable — no append-only trigger; the immutable indexing record is the <c>document_indexed</c>
/// audit-log entry (D56).
/// </summary>
public sealed class EmbeddingJobStore : IDisposable
{
    readonly SqliteConnection _conn;
    readonly object _lock = new();

    public EmbeddingJobStore(IOptions<AuditOptions> auditOptions)
    {
        _conn = AuditDbPath.OpenConnection(auditOptions.Value.DbPath);
    }

    public string Enqueue(string fileId, string tier)
    {
        lock (_lock)
        {
            var id = Guid.NewGuid().ToString();
            using var cmd = _conn.CreateCommand();
            cmd.CommandText = """
                INSERT INTO embedding_jobs (id, file_id, tier, status, enqueued_at)
                VALUES (@id, @fid, @tier, 'queued', @at)
                """;
            P(cmd, "@id", id); P(cmd, "@fid", fileId); P(cmd, "@tier", tier);
            P(cmd, "@at", DateTime.UtcNow.ToString("o"));
            cmd.ExecuteNonQuery();
            return id;
        }
    }

    /// <summary>Oldest queued job, or null. Single-flight: the worker drains one file at a time.</summary>
    public EmbeddingJob? GetNextQueued()
    {
        lock (_lock)
        {
            using var cmd = _conn.CreateCommand();
            cmd.CommandText = JobSelect + " WHERE j.status='queued' ORDER BY j.enqueued_at LIMIT 1";
            using var r = cmd.ExecuteReader();
            return r.Read() ? Read(r) : null;
        }
    }

    public void SetStatus(string jobId, string status, string? error = null, int? chunkCount = null,
        bool setStarted = false, bool setFinished = false)
    {
        lock (_lock)
        {
            var sets = new List<string> { "status=@s" };
            if (error is not null) sets.Add("error=@e");
            if (chunkCount is not null) sets.Add("chunk_count=@cc");
            if (setStarted) sets.Add("started_at=@now");
            if (setFinished) sets.Add("finished_at=@now");

            using var cmd = _conn.CreateCommand();
            cmd.CommandText = $"UPDATE embedding_jobs SET {string.Join(", ", sets)} WHERE id=@id";
            P(cmd, "@s", status); P(cmd, "@id", jobId);
            if (error is not null) P(cmd, "@e", error);
            if (chunkCount is not null) P(cmd, "@cc", chunkCount);
            if (setStarted || setFinished) P(cmd, "@now", DateTime.UtcNow.ToString("o"));
            cmd.ExecuteNonQuery();
        }
    }

    /// <summary>On startup, reset any in-flight job (parsing/embedding) back to queued so a crash
    /// mid-index re-runs idempotently (delete-then-insert, D56/§4.8).</summary>
    public int ResetInFlight()
    {
        lock (_lock)
        {
            using var cmd = _conn.CreateCommand();
            cmd.CommandText = "UPDATE embedding_jobs SET status='queued' WHERE status IN ('parsing','embedding')";
            return cmd.ExecuteNonQuery();
        }
    }

    /// <summary>All jobs, newest first (for GET /api/index/jobs).</summary>
    public IReadOnlyList<EmbeddingJob> ListJobs()
    {
        lock (_lock)
        {
            var jobs = new List<EmbeddingJob>();
            using var cmd = _conn.CreateCommand();
            cmd.CommandText = JobSelect + " ORDER BY j.enqueued_at DESC";
            using var r = cmd.ExecuteReader();
            while (r.Read()) jobs.Add(Read(r));
            return jobs;
        }
    }

    /// <summary>Latest status per file_id (for the registry's <c>index_status</c> join, §4.1).</summary>
    public IReadOnlyDictionary<string, string> LatestStatusByFile()
    {
        lock (_lock)
        {
            var map = new Dictionary<string, string>(StringComparer.Ordinal);
            using var cmd = _conn.CreateCommand();
            // Highest rowid per file_id wins (latest enqueue).
            cmd.CommandText = """
                SELECT file_id, status FROM embedding_jobs
                WHERE rowid IN (SELECT MAX(rowid) FROM embedding_jobs GROUP BY file_id)
                """;
            using var r = cmd.ExecuteReader();
            while (r.Read()) map[r.GetString(0)] = r.GetString(1);
            return map;
        }
    }

    const string JobSelect = """
        SELECT j.id, j.file_id, j.tier, j.status, j.error, j.enqueued_at, j.started_at, j.finished_at,
               j.chunk_count, (SELECT file_name FROM source_files sf WHERE sf.id = j.file_id) AS file_name
        FROM embedding_jobs j
        """;

    static EmbeddingJob Read(SqliteDataReader r) => new(
        r.GetString(0), r.GetString(1), r.GetString(2), r.GetString(3),
        r.IsDBNull(4) ? null : r.GetString(4),
        r.GetString(5),
        r.IsDBNull(6) ? null : r.GetString(6),
        r.IsDBNull(7) ? null : r.GetString(7),
        r.IsDBNull(8) ? null : r.GetInt32(8),
        r.IsDBNull(9) ? null : r.GetString(9));

    static void P(SqliteCommand cmd, string name, object? value) =>
        cmd.Parameters.AddWithValue(name, value ?? DBNull.Value);

    public void Dispose() => _conn.Dispose();
}
