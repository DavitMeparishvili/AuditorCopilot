using AuditorCopilot.Core.Models;
using DuckDB.NET.Data;
using Microsoft.Extensions.Logging;

namespace AuditorCopilot.Infrastructure.DuckDb;

/// <summary>
/// Enumerates CSV files in the engagement root and infers their columns via DuckDB
/// DESCRIBE, so the agent is told the exact column names of on-disk files up front and
/// does not have to guess a schema it cannot see (which produces binder errors).
/// </summary>
public sealed class EngagementFileInspector(string engagementRoot, ILogger<EngagementFileInspector> logger)
{
    public IReadOnlyList<EngagementFileInfo> Inspect(DuckDBConnection conn)
    {
        var result = new List<EngagementFileInfo>();
        if (!Directory.Exists(engagementRoot))
            return result;

        foreach (var path in Directory.EnumerateFiles(engagementRoot, "*.csv", SearchOption.TopDirectoryOnly))
        {
            try
            {
                var p = path.Replace('\\', '/').Replace("'", "''");
                using var cmd = conn.CreateCommand();
                // DESCRIBE returns one row per column; column_name is the first field.
                cmd.CommandText = $"DESCRIBE SELECT * FROM read_csv_auto('{p}')";
                var cols = new List<string>();
                using var reader = cmd.ExecuteReader();
                while (reader.Read())
                    cols.Add(reader.GetString(0));
                result.Add(new EngagementFileInfo(Path.GetFileName(path), cols));
            }
            catch (Exception ex)
            {
                logger.LogWarning(ex, "Could not inspect engagement file {File}", path);
            }
        }
        return result;
    }
}
