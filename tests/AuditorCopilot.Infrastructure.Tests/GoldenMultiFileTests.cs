using AuditorCopilot.Core.Normalization;
using AuditorCopilot.Infrastructure.DuckDb;
using Microsoft.Extensions.Options;

namespace AuditorCopilot.Infrastructure.Tests;

/// <summary>
/// Phase 2 multi-file golden math (T-213): read_xlsx parity with the CSV path and the
/// normalize_amount UDF active over a full-column scan. CI gate — drift fails the build.
/// </summary>
public sealed class GoldenMultiFileTests
{
    readonly DuckDbConnectionFactory _factory =
        new(Options.Create(new DuckOptions()), new AccountingFormatNormalizer());
    readonly string _golden;

    public GoldenMultiFileTests()
    {
        var dir = AppContext.BaseDirectory;
        while (dir != null && !Directory.Exists(Path.Combine(dir, "tests", "fixtures", "golden")))
            dir = Path.GetDirectoryName(dir);
        _golden = Path.Combine(dir!, "tests", "fixtures", "golden");
    }

    string P(string f) => Path.Combine(_golden, f).Replace('\\', '/');

    decimal? Scalar(string sql)
    {
        using var conn = _factory.CreateRunConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = sql;
        var r = cmd.ExecuteScalar();
        return r is null or DBNull ? null : Convert.ToDecimal(r);
    }

    [Fact]
    public void NormalizeUdfParsesAccountingNegativeInAggregate()
    {
        // REF151 ledger amount is "(1234.56)" — accounting negative.
        var v = Scalar($"SELECT normalize_amount(CAST(amount AS VARCHAR)) FROM read_csv_auto('{P("ledger.csv")}') WHERE reference = 'REF151'");
        Assert.Equal(-1234.56m, v);
    }

    [Fact]
    public void NormalizeAcceptsAlreadyNumericDecimalInput()
    {
        // Regression: when the amount column is already typed DECIMAL (e.g. ingested from a
        // selected Excel range), the LLM may call normalize_amount(amount) with no cast. The
        // macro must cast to VARCHAR internally rather than failing to bind.
        var v = Scalar("SELECT normalize_amount(CAST(1234.56 AS DECIMAL(28,2)))");
        Assert.Equal(1234.56m, v);
    }

    [Fact]
    public void NormalizeAcceptsDoubleInputAndNull()
    {
        Assert.Equal(-42m, Scalar("SELECT normalize_amount(CAST(-42.0 AS DOUBLE))"));
        Assert.Null(Scalar("SELECT normalize_amount(CAST(NULL AS DECIMAL(28,2)))"));
    }

    [Fact]
    public void ReadXlsxTotalMatchesCsvTotal()
    {
        var csv = Scalar($"SELECT SUM(normalize_amount(CAST(amount AS VARCHAR))) FROM read_csv_auto('{P("ledger.csv")}')");
        var xlsx = Scalar($"SELECT SUM(normalize_amount(CAST(amount AS VARCHAR))) FROM read_xlsx('{P("ledger.xlsx")}')");
        Assert.NotNull(csv);
        Assert.Equal(csv, xlsx);
    }

    [Fact]
    public void ReadXlsxRowCountMatchesCsv()
    {
        var csv = Scalar($"SELECT COUNT(*) FROM read_csv_auto('{P("ledger.csv")}')");
        var xlsx = Scalar($"SELECT COUNT(*) FROM read_xlsx('{P("ledger.xlsx")}')");
        Assert.Equal(csv, xlsx);
    }

    [Fact]
    public void MultiFileJoinVarianceIsDeterministic()
    {
        var sql = $"""
            SELECT CAST(l.amount AS DECIMAL(28,2)) - CAST(b.amount AS DECIMAL(28,2)) AS delta
            FROM read_csv_auto('{P("ledger.csv")}') l
            JOIN read_csv_auto('{P("bank.csv")}') b ON l.reference = b.reference
            WHERE l.reference = 'REF019' LIMIT 1
            """;
        var r1 = Scalar(sql);
        var r2 = Scalar(sql);
        Assert.Equal(250.00m, r1);
        Assert.Equal(r1, r2);
    }
}
