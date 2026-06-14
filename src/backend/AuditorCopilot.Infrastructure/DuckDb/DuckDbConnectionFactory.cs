using DuckDB.NET.Data;
using Microsoft.Extensions.Options;

namespace AuditorCopilot.Infrastructure.DuckDb;

public sealed class DuckDbConnectionFactory(IOptions<DuckOptions> options)
{
    readonly DuckOptions _options = options.Value;

    /// <summary>Creates a configured in-memory DuckDB connection for a single run.</summary>
    public DuckDBConnection CreateRunConnection()
    {
        var conn = new DuckDBConnection("DataSource=:memory:");
        conn.Open();

        // memory_limit is runtime-settable. enable_external_access is a startup-only
        // option (defaults to true) — setting it after the DB is running throws
        // "Cannot enable external access while database is running", so we rely on the
        // default. File reads stay scoped by SqlGuard path validation (§6.5/§8.2 M1).
        using var cmd = conn.CreateCommand();
        cmd.CommandText = $"SET memory_limit='{_options.MemoryLimit}';";
        cmd.ExecuteNonQuery();

        return conn;
    }
}
