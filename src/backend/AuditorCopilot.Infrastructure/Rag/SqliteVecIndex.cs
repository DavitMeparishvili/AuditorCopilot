using System.Text.Json;
using AuditorCopilot.Core.Rag;
using Microsoft.Data.Sqlite;

namespace AuditorCopilot.Infrastructure.Rag;

/// <summary>
/// Per-scope vector + keyword store backed by a single SQLite file (D54). v1 uses a managed brute-force
/// cosine scan over the child-vector table plus built-in FTS5 (the sanctioned fallback that avoids the
/// native <c>sqlite-vec</c> load risk across Win/Mac, §9; swapping in <c>vec0</c> is an ADR-004 decision
/// behind this same interface). Re-index is delete-then-insert (D56): the index is a regenerable cache,
/// not an audit artifact — there is no append-only trigger.
/// </summary>
public sealed class SqliteVecIndex : IDocumentIndex, IDisposable
{
    readonly SqliteConnection _conn;
    public string Tier { get; }

    public SqliteVecIndex(string dbPath, string tier)
    {
        Tier = tier;
        var dir = Path.GetDirectoryName(Path.GetFullPath(dbPath));
        if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
        _conn = new SqliteConnection($"Data Source={dbPath};Pooling=False");
        _conn.Open();
        IndexDbMigrator.Apply(_conn);
    }

    public async Task UpsertAsync(DocumentIndexEntry file, IReadOnlyList<Chunk> chunks, float[][] childVectors, CancellationToken ct)
    {
        await DeleteByFileAsync(file.FileId, ct);

        using var tx = _conn.BeginTransaction();

        using (var cmd = _conn.CreateCommand())
        {
            cmd.Transaction = tx;
            cmd.CommandText = """
                INSERT INTO document_files
                  (file_id, file_path, file_name, content_hash, page_count, language, tier, embed_model, chunk_count, indexed_at)
                VALUES (@id, @path, @name, @hash, @pc, @lang, @tier, @model, @cc, @at)
                """;
            P(cmd, "@id", file.FileId); P(cmd, "@path", file.FilePath); P(cmd, "@name", file.FileName);
            P(cmd, "@hash", file.ContentHash); P(cmd, "@pc", file.PageCount); P(cmd, "@lang", file.Language);
            P(cmd, "@tier", file.Tier); P(cmd, "@model", file.EmbedModel); P(cmd, "@cc", file.ChunkCount);
            P(cmd, "@at", DateTime.UtcNow.ToString("o"));
            cmd.ExecuteNonQuery();
        }

        var childIndex = 0;
        foreach (var chunk in chunks)
        {
            using (var cmd = _conn.CreateCommand())
            {
                cmd.Transaction = tx;
                cmd.CommandText = """
                    INSERT INTO document_chunks
                      (chunk_id, file_id, parent_id, level, ordinal, page_start, page_end, bbox_json, heading, text, token_count)
                    VALUES (@id, @fid, @pid, @lvl, @ord, @ps, @pe, @bbox, @head, @text, @tc)
                    """;
                P(cmd, "@id", chunk.ChunkId); P(cmd, "@fid", file.FileId); P(cmd, "@pid", chunk.ParentId);
                P(cmd, "@lvl", chunk.LevelString); P(cmd, "@ord", chunk.Ordinal);
                P(cmd, "@ps", chunk.PageStart); P(cmd, "@pe", chunk.PageEnd);
                P(cmd, "@bbox", chunk.Bbox is null ? null : JsonSerializer.Serialize(chunk.Bbox));
                P(cmd, "@head", chunk.Heading); P(cmd, "@text", chunk.Text); P(cmd, "@tc", chunk.TokenCount);
                cmd.ExecuteNonQuery();
            }

            if (chunk.Level != ChunkLevel.Child) continue;

            // Only children are embedded + FTS-indexed (D53).
            var vec = childIndex < childVectors.Length ? childVectors[childIndex] : [];
            childIndex++;

            using (var cmd = _conn.CreateCommand())
            {
                cmd.Transaction = tx;
                cmd.CommandText = "INSERT INTO vec_chunks (chunk_id, file_id, embedding) VALUES (@id, @fid, @e)";
                P(cmd, "@id", chunk.ChunkId); P(cmd, "@fid", file.FileId);
                P(cmd, "@e", FloatsToBytes(vec));
                cmd.ExecuteNonQuery();
            }
            using (var cmd = _conn.CreateCommand())
            {
                cmd.Transaction = tx;
                cmd.CommandText = "INSERT INTO fts_chunks (chunk_id, text) VALUES (@id, @text)";
                P(cmd, "@id", chunk.ChunkId); P(cmd, "@text", chunk.Text);
                cmd.ExecuteNonQuery();
            }
        }

        tx.Commit();
        await Task.CompletedTask;
    }

    public Task DeleteByFileAsync(string fileId, CancellationToken ct)
    {
        using var tx = _conn.BeginTransaction();
        Exec(tx, "DELETE FROM fts_chunks WHERE chunk_id IN (SELECT chunk_id FROM document_chunks WHERE file_id=@f)", fileId);
        Exec(tx, "DELETE FROM vec_chunks WHERE file_id=@f", fileId);
        Exec(tx, "DELETE FROM document_chunks WHERE file_id=@f", fileId);
        Exec(tx, "DELETE FROM document_files WHERE file_id=@f", fileId);
        tx.Commit();
        return Task.CompletedTask;
    }

    public Task<int> CountByFileAsync(string fileId, CancellationToken ct)
    {
        using var cmd = _conn.CreateCommand();
        cmd.CommandText = "SELECT COUNT(*) FROM document_chunks WHERE file_id=@f";
        P(cmd, "@f", fileId);
        return Task.FromResult(Convert.ToInt32(cmd.ExecuteScalar()));
    }

    public Task<IReadOnlyList<RawHit>> VecSearchAsync(float[] queryVec, int k, CancellationToken ct)
    {
        var hits = new List<RawHit>();
        using (var cmd = _conn.CreateCommand())
        {
            cmd.CommandText = "SELECT chunk_id, embedding FROM vec_chunks";
            using var r = cmd.ExecuteReader();
            while (r.Read())
            {
                var id = r.GetString(0);
                var vec = BytesToFloats((byte[])r["embedding"]);
                hits.Add(new RawHit(id, CosineSim(queryVec, vec)));
            }
        }
        // Vectors are L2-normalized, so cosine == dot product; higher is nearer. Deterministic order.
        IReadOnlyList<RawHit> ordered = hits
            .OrderByDescending(h => h.Score)
            .ThenBy(h => h.ChunkId, StringComparer.Ordinal)
            .Take(k)
            .ToList();
        return Task.FromResult(ordered);
    }

    public Task<IReadOnlyList<RawHit>> FtsSearchAsync(string queryText, int k, CancellationToken ct)
    {
        var match = BuildMatchQuery(queryText);
        var hits = new List<RawHit>();
        if (match.Length > 0)
        {
            using var cmd = _conn.CreateCommand();
            cmd.CommandText = "SELECT chunk_id, bm25(fts_chunks) AS score FROM fts_chunks WHERE fts_chunks MATCH @q ORDER BY score LIMIT @k";
            P(cmd, "@q", match); P(cmd, "@k", k);
            using var r = cmd.ExecuteReader();
            while (r.Read())
                hits.Add(new RawHit(r.GetString(0), r.IsDBNull(1) ? 0 : r.GetDouble(1)));
        }
        return Task.FromResult<IReadOnlyList<RawHit>>(hits);
    }

    public Task<ParentResult?> GetParentAsync(string childChunkId, CancellationToken ct)
    {
        string? parentId, fileId;
        using (var cmd = _conn.CreateCommand())
        {
            cmd.CommandText = "SELECT parent_id, file_id, level FROM document_chunks WHERE chunk_id=@id";
            P(cmd, "@id", childChunkId);
            using var r = cmd.ExecuteReader();
            if (!r.Read()) return Task.FromResult<ParentResult?>(null);
            parentId = r.IsDBNull(0) ? null : r.GetString(0);
            fileId = r.GetString(1);
            // If this is already a parent, roll it up to itself.
            if (string.Equals(r.GetString(2), "parent", StringComparison.Ordinal)) parentId = childChunkId;
        }
        // Child with no parent_id (defensive): treat the child as its own citation target.
        parentId ??= childChunkId;
        return Task.FromResult(LoadParent(parentId!, fileId!));
    }

    // ── Helpers ───────────────────────────────────────────────────────────────────

    ParentResult? LoadParent(string parentId, string fileId)
    {
        Chunk? parent = null;
        using (var cmd = _conn.CreateCommand())
        {
            cmd.CommandText = """
                SELECT parent_id, level, ordinal, page_start, page_end, bbox_json, heading, text, token_count
                FROM document_chunks WHERE chunk_id=@id
                """;
            P(cmd, "@id", parentId);
            using var r = cmd.ExecuteReader();
            if (r.Read())
            {
                parent = new Chunk(
                    ChunkId: parentId,
                    ParentId: r.IsDBNull(0) ? null : r.GetString(0),
                    Level: string.Equals(r.GetString(1), "child", StringComparison.Ordinal) ? ChunkLevel.Child : ChunkLevel.Parent,
                    Ordinal: r.GetInt32(2),
                    PageStart: r.IsDBNull(3) ? 0 : r.GetInt32(3),
                    PageEnd: r.IsDBNull(4) ? 0 : r.GetInt32(4),
                    Bbox: r.IsDBNull(5) ? null : JsonSerializer.Deserialize<double[]>(r.GetString(5)),
                    Heading: r.IsDBNull(6) ? null : r.GetString(6),
                    Text: r.GetString(7),
                    TokenCount: r.GetInt32(8));
            }
        }
        if (parent is null) return null;

        using (var cmd = _conn.CreateCommand())
        {
            cmd.CommandText = "SELECT file_name, file_path FROM document_files WHERE file_id=@f";
            P(cmd, "@f", fileId);
            using var r = cmd.ExecuteReader();
            var name = r.Read() ? r.GetString(0) : "";
            var path = name.Length > 0 ? r.GetString(1) : "";
            return new ParentResult(parent, name, path);
        }
    }

    /// <summary>FTS5 MATCH from a free-text question: alphanumeric tokens OR-ed, each quoted as a literal
    /// so punctuation never breaks MATCH syntax. The same unicode61 tokenization on both sides lets
    /// exact tokens (clause "4.2" → 4,2; "$12,000" → 12,000) recall their chunk (§6.6).</summary>
    static string BuildMatchQuery(string question)
    {
        var tokens = new List<string>();
        foreach (var raw in (question ?? "").Split([' ', '\t', '\n', '\r', '.', ',', ';', ':', '(', ')', '"', '\'', '$', '/', '\\', '-'],
                     StringSplitOptions.RemoveEmptyEntries))
        {
            var t = new string(raw.Where(char.IsLetterOrDigit).ToArray());
            if (t.Length > 0) tokens.Add("\"" + t + "\"");
        }
        return string.Join(" OR ", tokens.Distinct());
    }

    static byte[] FloatsToBytes(float[] v)
    {
        var bytes = new byte[v.Length * sizeof(float)];
        Buffer.BlockCopy(v, 0, bytes, 0, bytes.Length);
        return bytes;
    }

    static float[] BytesToFloats(byte[] b)
    {
        var v = new float[b.Length / sizeof(float)];
        Buffer.BlockCopy(b, 0, v, 0, b.Length);
        return v;
    }

    static double CosineSim(float[] a, float[] b)
    {
        if (a.Length == 0 || b.Length == 0 || a.Length != b.Length) return 0;
        double dot = 0;
        for (var i = 0; i < a.Length; i++) dot += (double)a[i] * b[i];
        return dot; // inputs L2-normalized
    }

    void Exec(SqliteTransaction tx, string sql, string fileId)
    {
        using var cmd = _conn.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = sql;
        P(cmd, "@f", fileId);
        cmd.ExecuteNonQuery();
    }

    static void P(SqliteCommand cmd, string name, object? value) =>
        cmd.Parameters.AddWithValue(name, value ?? DBNull.Value);

    public void Dispose() => _conn.Dispose();
}
