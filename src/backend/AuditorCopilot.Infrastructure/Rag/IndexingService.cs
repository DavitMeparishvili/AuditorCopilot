using System.Text.Json;
using AuditorCopilot.Core.Embeddings;
using AuditorCopilot.Core.Rag;
using AuditorCopilot.Infrastructure.Audit;
using AuditorCopilot.Infrastructure.Files;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace AuditorCopilot.Infrastructure.Rag;

/// <summary>
/// Background single-flight indexer (D5B, §4.8). Drains <c>embedding_jobs</c> one file at a time:
/// parse → chunk → sub-chunk → embed (local ONNX) → delete-then-insert into the tier-matched index DB
/// (D54/D56) → append the immutable <c>document_indexed</c> audit entry → <c>ready</c>. Surfaces
/// <c>unindexed→parsing→embedding→ready/failed</c> via SignalR. Never holds the agent run-lock and never
/// calls the LLM — indexing is fully offline (§16.2). A failure never leaves a partial index (Upsert is
/// transactional + delete-then-insert).
/// </summary>
public sealed class IndexingService(
    EmbeddingJobStore jobStore,
    SourceFileRegistry registry,
    IPdfExtractor extractor,
    IEmbedder embedder,
    ITokenizer tokenizer,
    AuditStore auditStore,
    IIndexingNotifier notifier,
    IOptions<RagOptions> options,
    ILogger<IndexingService> logger) : BackgroundService
{
    readonly RagOptions _opt = options.Value;
    static readonly TimeSpan PollInterval = TimeSpan.FromMilliseconds(500);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        // A crash mid-index left in-flight jobs; reset them so they re-run (idempotent, D56).
        jobStore.ResetInFlight();

        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                if (!await ProcessNextAsync(stoppingToken))
                    await Task.Delay(PollInterval, stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { break; }
            catch (Exception ex)
            {
                logger.LogError(ex, "Indexing loop iteration failed");
                await Task.Delay(PollInterval, stoppingToken);
            }
        }
    }

    /// <summary>Processes the next queued job, if any. Returns false when the queue is empty.
    /// Exposed so tests can drive indexing deterministically without the background loop.</summary>
    public async Task<bool> ProcessNextAsync(CancellationToken ct)
    {
        var job = jobStore.GetNextQueued();
        if (job is null) return false;
        await ProcessJobAsync(job, ct);
        return true;
    }

    async Task ProcessJobAsync(EmbeddingJob job, CancellationToken ct)
    {
        try
        {
            jobStore.SetStatus(job.Id, "parsing", setStarted: true);
            await notifier.IndexingStatusAsync(job.FileId, "parsing", null, null, ct);

            var record = registry.Get(job.FileId)
                ?? throw new InvalidOperationException($"File {job.FileId} not found in registry");

            var doc = extractor.Extract(record.FilePath);
            if (!doc.HasTextLayer)
                throw new InvalidOperationException("PDF has no extractable text layer (scanned/image PDF)");

            var chunkExtractor = new ChunkExtractor(tokenizer);
            var subChunker = new SubChunker(tokenizer, _opt.ChunkSize, _opt.ChunkOverlap);

            var allChunks = new List<Chunk>();
            var childTexts = new List<string>();
            foreach (var parent in chunkExtractor.Extract(doc))
            {
                allChunks.Add(parent);
                foreach (var child in subChunker.Split(parent))
                {
                    allChunks.Add(child);
                    childTexts.Add(child.Text);
                }
            }

            ct.ThrowIfCancellationRequested();
            jobStore.SetStatus(job.Id, "embedding");
            await notifier.IndexingStatusAsync(job.FileId, "embedding", null, null, ct);

            var vectors = embedder.EmbedBatch(childTexts).Select(e => e.Vector).ToArray();

            var indexPath = ResolveIndexPath(job.Tier);
            using (var index = new SqliteVecIndex(indexPath, job.Tier))
            {
                var entry = new DocumentIndexEntry(
                    FileId: record.Id, FilePath: record.FilePath, FileName: record.FileName,
                    ContentHash: record.FileHash, PageCount: doc.PageCount, Language: doc.Language,
                    Tier: job.Tier, EmbedModel: embedder.ModelId, ChunkCount: allChunks.Count);
                await index.UpsertAsync(entry, allChunks, vectors, ct);
            }

            // Immutable record of indexing in the hash chain (D56); the index DB is a regenerable cache.
            auditStore.Append(new AuditEntry
            {
                UserId = "system",
                RunId = "system",
                EntryType = "document_indexed",
                Action = "index",
                TargetJson = JsonSerializer.Serialize(new
                {
                    file_id = record.Id,
                    tier = job.Tier,
                    chunk_count = allChunks.Count,
                    embed_model = embedder.ModelId,
                    content_hash = record.FileHash,
                }),
                Status = "ready",
            });

            jobStore.SetStatus(job.Id, "ready", chunkCount: allChunks.Count, setFinished: true);
            await notifier.IndexingStatusAsync(job.FileId, "ready", allChunks.Count, null, ct);
            logger.LogInformation("Indexed {File} → {Chunks} chunks ({Tier})", record.FileName, allChunks.Count, job.Tier);
        }
        catch (OperationCanceledException)
        {
            // Shutdown mid-job — reset to queued so it re-runs on restart (delete-then-insert, idempotent).
            jobStore.SetStatus(job.Id, "queued");
            throw;
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Indexing job {Job} (file {File}) failed", job.Id, job.FileId);
            jobStore.SetStatus(job.Id, "failed", error: ex.Message, setFinished: true);
            await notifier.IndexingStatusAsync(job.FileId, "failed", null, ex.Message, CancellationToken.None);
        }
    }

    string ResolveIndexPath(string tier) => tier switch
    {
        "global" => _opt.GlobalIndexPath
            ?? throw new InvalidOperationException("Rag:GlobalIndexPath is not configured for the global tier"),
        _ => _opt.EngagementIndexPath
            ?? throw new InvalidOperationException("Rag:EngagementIndexPath is not configured"),
    };
}
