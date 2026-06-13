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

        using var cmd = conn.CreateCommand();
        cmd.CommandText = $"SET memory_limit='{_options.MemoryLimit}'; SET enable_external_access=true;";
        cmd.ExecuteNonQuery();

        return conn;
    }
}
