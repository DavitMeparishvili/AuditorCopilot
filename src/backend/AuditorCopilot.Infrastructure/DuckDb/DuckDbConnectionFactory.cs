using AuditorCopilot.Core.Normalization;
using DuckDB.NET.Data;
using Microsoft.Extensions.Options;

namespace AuditorCopilot.Infrastructure.DuckDb;

public sealed class DuckDbConnectionFactory(
    IOptions<DuckOptions> options,
    AccountingFormatNormalizer normalizer)
{
    readonly DuckOptions _options = options.Value;
    static readonly NormalizationOptions NormOpts = NormalizationOptions.Default;

    /// <summary>Creates a configured in-memory DuckDB connection for a single run.</summary>
    public DuckDBConnection CreateRunConnection()
    {
        var conn = new DuckDBConnection("DataSource=:memory:");
        conn.Open();

        // memory_limit is runtime-settable. enable_external_access is a startup-only
        // option (defaults to true) — setting it after the DB is running throws
        // "Cannot enable external access while database is running", so we rely on the
        // default. File reads stay scoped by SqlGuard path validation (§6.5/§8.2 M1).
        using (var cmd = conn.CreateCommand())
        {
            cmd.CommandText = $"SET memory_limit='{_options.MemoryLimit}';";
            cmd.ExecuteNonQuery();
        }

        RegisterNormalizeAmount(conn);
        return conn;
    }

    /// <summary>
    /// Registers the <c>normalize_amount(ANY) → DECIMAL</c> normalizer (§4.4). The C# UDF
    /// (<c>normalize_amount_impl</c>) takes a VARCHAR and runs the accounting-format normalizer
    /// per cell; unparseable cells become NULL. A thin SQL macro fronts it as
    /// <c>normalize_amount</c> and casts its argument to VARCHAR first, so the function accepts
    /// any column type — already-typed numeric columns (DECIMAL/DOUBLE/INTEGER) as well as raw
    /// text — without the caller (or the LLM) having to add an explicit cast. Callers cast the
    /// result to DECIMAL(28,N) as needed.
    /// </summary>
    void RegisterNormalizeAmount(DuckDBConnection conn)
    {
        conn.RegisterScalarFunction<string, decimal?>("normalize_amount_impl", (readers, writer, rowCount) =>
        {
            for (ulong i = 0; i < rowCount; i++)
            {
                string? raw;
                try { raw = readers[0].GetValue<string?>(i); }
                catch { raw = null; }

                if (raw is null) { writer.WriteNull(i); continue; }

                var result = normalizer.TryNormalize(raw, NormOpts);
                if (result.Succeeded && result.Value.HasValue)
                    writer.WriteValue(result.Value.Value, i);
                else
                    writer.WriteNull(i);
            }
        });

        // Macro front-end: CAST the argument to VARCHAR so numeric columns bind too. CAST(NULL)
        // stays NULL, which the impl maps straight to NULL. This runs in our init code, not via
        // SqlGuard, so the CREATE is allowed; agent SQL only ever references normalize_amount.
        using var cmd = conn.CreateCommand();
        cmd.CommandText =
            "CREATE OR REPLACE MACRO normalize_amount(x) AS normalize_amount_impl(CAST(x AS VARCHAR));";
        cmd.ExecuteNonQuery();
    }
}
