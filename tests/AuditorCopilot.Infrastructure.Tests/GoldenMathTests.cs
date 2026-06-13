using AuditorCopilot.Infrastructure.DuckDb;
using DuckDB.NET.Data;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace AuditorCopilot.Infrastructure.Tests;

/// <summary>
/// Golden math assertions: verifies that the fixture CSVs produce expected query results
/// and that re-running the same query yields identical results.
/// CI gate: test failure = golden drift.
/// </summary>
public sealed class GoldenMathTests : IDisposable
{
    readonly DuckDBConnection _conn;
    readonly SqlGuard _guard;
    readonly string _fixturesPath;

    public GoldenMathTests()
    {
        // Walk up from test output dir to find fixtures
        _fixturesPath = FindFixturesPath();
        _conn = new DuckDBConnection("DataSource=:memory:");
        _conn.Open();
        _guard = new SqlGuard(_fixturesPath, 100_000);
    }

    [Fact]
    public void REF019_LedgerMinusBankEquals250()
    {
        var ledgerPath = Path.Combine(_fixturesPath, "golden", "ledger.csv").Replace("\\", "/");
        var bankPath = Path.Combine(_fixturesPath, "golden", "bank.csv").Replace("\\", "/");
        var sql = _guard.Guard($"""
            SELECT
              CAST(l.amount AS DECIMAL(28,2)) - CAST(b.amount AS DECIMAL(28,2)) AS delta
            FROM read_csv_auto('{ledgerPath}') l
            JOIN read_csv_auto('{bankPath}') b ON l.reference = b.reference
            WHERE l.reference = 'REF019'
            LIMIT 1
            """);
        var result = ExecuteScalar(sql);
        Assert.Equal(250.00m, Convert.ToDecimal(result));
    }

    [Fact]
    public void REF047_BankMinusLedgerEquals200()
    {
        var ledgerPath = Path.Combine(_fixturesPath, "golden", "ledger.csv").Replace("\\", "/");
        var bankPath = Path.Combine(_fixturesPath, "golden", "bank.csv").Replace("\\", "/");
        var sql = _guard.Guard($"""
            SELECT
              CAST(b.amount AS DECIMAL(28,2)) - CAST(l.amount AS DECIMAL(28,2)) AS delta
            FROM read_csv_auto('{ledgerPath}') l
            JOIN read_csv_auto('{bankPath}') b ON l.reference = b.reference
            WHERE l.reference = 'REF047'
            LIMIT 1
            """);
        var result = ExecuteScalar(sql);
        Assert.Equal(200.00m, Convert.ToDecimal(result));
    }

    [Fact]
    public void ReRunYieldsIdenticalResults()
    {
        var ledgerPath = Path.Combine(_fixturesPath, "golden", "ledger.csv").Replace("\\", "/");
        var sql = _guard.Guard($"SELECT COUNT(*) FROM read_csv_auto('{ledgerPath}')");
        var r1 = ExecuteScalar(sql);
        var r2 = ExecuteScalar(sql);
        Assert.Equal(r1, r2);
    }

    object? ExecuteScalar(string sql)
    {
        using var cmd = _conn.CreateCommand();
        cmd.CommandText = sql;
        return cmd.ExecuteScalar();
    }

    static string FindFixturesPath()
    {
        var dir = AppContext.BaseDirectory;
        while (dir != null)
        {
            var candidate = Path.Combine(dir, "tests", "fixtures");
            if (Directory.Exists(candidate)) return candidate;
            dir = Path.GetDirectoryName(dir);
        }
        throw new DirectoryNotFoundException("Cannot find tests/fixtures from " + AppContext.BaseDirectory);
    }

    public void Dispose() => _conn.Dispose();
}
