using Microsoft.Data.Sqlite;

namespace AuditorCopilot.Infrastructure.Audit;

/// <summary>
/// Single source of truth for resolving the audit DB file path and connection string.
/// Both <see cref="AuditStore"/> and the Phase 2 migration runner / source-file registry
/// point at the same SQLite file.
/// </summary>
public static class AuditDbPath
{
    public static string Resolve(string configuredPath)
    {
        var path = Environment.ExpandEnvironmentVariables(configuredPath);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        return path;
    }

    public static string ConnectionString(string configuredPath) =>
        $"Data Source={Resolve(configuredPath)};Pooling=False";

    /// <summary>
    /// Opens a connection to the shared audit DB and configures WAL mode + busy_timeout so that
    /// multiple persistent connections to the same file (AuditStore, EmbeddingJobStore, etc.)
    /// can coexist without immediately throwing SQLITE_BUSY on concurrent writes.
    /// </summary>
    public static SqliteConnection OpenConnection(string configuredPath)
    {
        var conn = new SqliteConnection(ConnectionString(configuredPath));
        conn.Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "PRAGMA journal_mode=WAL; PRAGMA busy_timeout=5000;";
        cmd.ExecuteNonQuery();
        return conn;
    }
}
