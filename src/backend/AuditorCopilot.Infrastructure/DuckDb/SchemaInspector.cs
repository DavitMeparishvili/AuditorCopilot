using DuckDB.NET.Data;

namespace AuditorCopilot.Infrastructure.DuckDb;

public sealed record SchemaColumn(string Name, string DuckDbType);

/// <summary>
/// Inspects a registered source file's columns + row count via DuckDB DESCRIBE/COUNT (§4.4).
/// The path is validated under the engagement root before any read; the read function is chosen
/// by extension (.csv → read_csv_auto, .xlsx → read_xlsx, .parquet → read_parquet).
/// </summary>
public sealed class SchemaInspector(DuckDbConnectionFactory factory, SqlGuard guard)
{
    public (IReadOnlyList<SchemaColumn> Columns, long RowCount) Inspect(string filePath)
    {
        var canonical = guard.CanonicalizeUnderRoot(filePath);
        var reader = ReadFunctionFor(canonical);
        var p = canonical.Replace('\\', '/').Replace("'", "''");

        using var conn = factory.CreateRunConnection();

        var columns = new List<SchemaColumn>();
        using (var cmd = conn.CreateCommand())
        {
            // DESCRIBE returns column_name, column_type, … one row per column.
            cmd.CommandText = $"DESCRIBE SELECT * FROM {reader}('{p}')";
            using var r = cmd.ExecuteReader();
            while (r.Read())
                columns.Add(new SchemaColumn(r.GetString(0), r.GetString(1)));
        }

        long rowCount;
        using (var cmd = conn.CreateCommand())
        {
            cmd.CommandText = $"SELECT COUNT(*) FROM {reader}('{p}')";
            rowCount = Convert.ToInt64(cmd.ExecuteScalar());
        }

        return (columns, rowCount);
    }

    static string ReadFunctionFor(string path) => Path.GetExtension(path).ToLowerInvariant() switch
    {
        ".xlsx" => "read_xlsx",
        ".parquet" => "read_parquet",
        _ => "read_csv_auto",
    };
}
