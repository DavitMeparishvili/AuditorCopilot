using System.Diagnostics;
using System.Text.Json;
using AuditorCopilot.Core.Agent;
using AuditorCopilot.Core.Models;
using DuckDB.NET.Data;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace AuditorCopilot.Infrastructure.DuckDb;

public sealed class ExecuteLedgerQueryTool : IToolHandler
{
    readonly DuckDBConnection _conn;
    readonly SqlGuard _guard;
    readonly DuckOptions _options;
    readonly ILogger<ExecuteLedgerQueryTool> _logger;

    public ExecuteLedgerQueryTool(
        DuckDBConnection conn,
        SqlGuard guard,
        IOptions<DuckOptions> options,
        ILogger<ExecuteLedgerQueryTool> logger)
    {
        _conn = conn;
        _guard = guard;
        _options = options.Value;
        _logger = logger;
    }

    public string ToolName => "execute_ledger_query";

    public ToolDefinition Definition => new(
        "execute_ledger_query",
        "Execute a read-only SQL SELECT query against the selected range and engagement CSV files. " +
        "DuckDB computes the result — never compute values yourself. " +
        "For monetary columns use normalize_amount(CAST(col AS VARCHAR)) — never cast raw accounting strings directly to DECIMAL.",
        """
        {
          "type": "object",
          "properties": {
            "sql": { "type": "string", "description": "The SQL SELECT query to execute" },
            "purpose": { "type": "string", "description": "Brief human-readable description of what this query computes" }
          },
          "required": ["sql", "purpose"]
        }
        """);

    public async Task<string> ExecuteAsync(string argumentsJson, CancellationToken ct)
    {
        JsonElement args;
        try { args = JsonDocument.Parse(argumentsJson).RootElement; }
        catch { return JsonSerializer.Serialize(new { error = "Invalid JSON arguments" }); }

        var sql = args.TryGetProperty("sql", out var sqlEl) ? sqlEl.GetString() ?? "" : "";
        var purpose = args.TryGetProperty("purpose", out var purpEl) ? purpEl.GetString() ?? "" : "";

        _logger.LogDebug("execute_ledger_query purpose={Purpose}", purpose);

        string guardedSql;
        try { guardedSql = _guard.Guard(sql); }
        catch (SqlGuardException ex)
        {
            _logger.LogWarning("SqlGuard rejected query: {Msg}", ex.Message);
            return JsonSerializer.Serialize(new { error = $"Query rejected by SqlGuard: {ex.Message}" });
        }

        var sw = Stopwatch.StartNew();
        try
        {
            using var cmd = _conn.CreateCommand();
            // DuckDB has no `statement_timeout` config parameter (that's PostgreSQL) —
            // setting it throws "unrecognized configuration parameter". Query-time
            // protection is the C#-level outer task timeout (rail R3); run the
            // guarded SQL directly. A DuckDB-native interrupt watchdog is a follow-up.
            cmd.CommandText = guardedSql;

            var columns = new List<string>();
            var rows = new List<List<object?>>();

            using var reader = await Task.Run(() => cmd.ExecuteReader(), ct);
            for (var i = 0; i < reader.FieldCount; i++)
                columns.Add(reader.GetName(i));

            while (await Task.Run(() => reader.Read(), ct))
            {
                var row = new List<object?>();
                for (var i = 0; i < reader.FieldCount; i++)
                    row.Add(reader.IsDBNull(i) ? null : reader.GetValue(i));
                rows.Add(row);
            }
            sw.Stop();

            return JsonSerializer.Serialize(new
            {
                columns,
                rows,
                row_count = rows.Count,
                elapsed_ms = sw.ElapsedMilliseconds,
                executed_sql = guardedSql
            });
        }
        catch (OperationCanceledException)
        {
            throw; // propagate — outer handles timeout vs cancel
        }
        catch (Exception ex)
        {
            sw.Stop();
            _logger.LogError(ex, "DuckDB query failed after {Ms}ms", sw.ElapsedMilliseconds);
            return JsonSerializer.Serialize(new
            {
                error = ex.Message,
                elapsed_ms = sw.ElapsedMilliseconds,
                executed_sql = guardedSql
            });
        }
    }
}
