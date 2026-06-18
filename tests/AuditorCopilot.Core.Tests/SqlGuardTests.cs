using AuditorCopilot.Core.Models;
using AuditorCopilot.Infrastructure.DuckDb;

namespace AuditorCopilot.Core.Tests;

public sealed class SqlGuardTests
{
    readonly SqlGuard _guard;
    readonly string _root;

    public SqlGuardTests()
    {
        _root = Path.Combine(Path.GetTempPath(), "ac_test_root_" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(_root);
        _guard = new SqlGuard(_root, 100_000);
    }

    // ── Happy paths ──

    [Fact]
    public void AcceptsPlainSelect()
    {
        var sql = "SELECT * FROM selected_range";
        var result = _guard.Guard(sql);
        Assert.Contains("SELECT", result, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void AcceptsWithSelect()
    {
        var sql = "WITH t AS (SELECT 1 AS x) SELECT * FROM t";
        var result = _guard.Guard(sql);
        Assert.NotNull(result);
    }

    [Fact]
    public void AcceptsReadCsvAutoUnderRoot()
    {
        var file = Path.Combine(_root, "data.csv");
        File.WriteAllText(file, "a,b\n1,2");
        var sql = $"SELECT * FROM read_csv_auto('{file}')";
        var result = _guard.Guard(sql);
        Assert.NotNull(result);
    }

    [Fact]
    public void AppendsLimitWhenMissing()
    {
        var sql = "SELECT * FROM selected_range";
        var result = _guard.Guard(sql);
        Assert.Contains("LIMIT", result, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void LowersOversizedLimit()
    {
        var sql = "SELECT * FROM selected_range LIMIT 999999";
        var result = _guard.Guard(sql);
        Assert.Contains("100000", result);
        Assert.DoesNotContain("999999", result);
    }

    [Fact]
    public void PreservesSmallLimit()
    {
        var sql = "SELECT * FROM selected_range LIMIT 10";
        var result = _guard.Guard(sql);
        Assert.Contains("LIMIT 10", result, StringComparison.OrdinalIgnoreCase);
    }

    // ── DML/DDL rejection ──

    [Theory]
    [InlineData("INSERT INTO t VALUES (1)")]
    [InlineData("UPDATE t SET a=1")]
    [InlineData("DELETE FROM t")]
    [InlineData("DROP TABLE t")]
    [InlineData("CREATE TABLE t (a INT)")]
    [InlineData("ALTER TABLE t ADD COLUMN x INT")]
    [InlineData("TRUNCATE TABLE t")]
    public void RejectsDml(string sql) =>
        Assert.Throws<SqlGuardException>(() => _guard.Guard(sql));

    // ── DuckDB-specific danger keywords ──

    [Theory]
    [InlineData("ATTACH 'foo.db'")]
    [InlineData("INSTALL httpfs")]
    [InlineData("LOAD httpfs")]
    [InlineData("COPY t FROM 'f.csv'")]
    [InlineData("PRAGMA database_list")]
    [InlineData("SET threads=1")]
    public void RejectsDangerousKeywords(string sql) =>
        Assert.Throws<SqlGuardException>(() => _guard.Guard(sql));

    // ── Multiple statements ──

    [Fact]
    public void RejectsMultiStatement() =>
        Assert.Throws<SqlGuardException>(() =>
            _guard.Guard("SELECT 1; SELECT 2"));

    // ── Trailing semicolon (common in LLM output) ──

    [Fact]
    public void AcceptsTrailingSemicolon()
    {
        // A single statement with a trailing ';' must be accepted, the ';' stripped,
        // and LIMIT appended cleanly (not spliced after the semicolon → invalid SQL).
        var result = _guard.Guard("SELECT * FROM selected_range;\n");
        Assert.DoesNotContain(";", result);
        Assert.Contains("LIMIT", result, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void RejectsMultiStatementEvenWithTrailingSemicolon() =>
        Assert.Throws<SqlGuardException>(() =>
            _guard.Guard("SELECT 1; SELECT 2;"));

    // ── Relative paths anchored to the engagement root ──

    [Fact]
    public void ResolvesRelativePathUnderRoot()
    {
        File.WriteAllText(Path.Combine(_root, "bank.csv"), "a,b\n1,2");
        var result = _guard.Guard("SELECT * FROM read_csv_auto('bank.csv')");
        var rootFwd = _root.Replace('\\', '/');
        Assert.Contains(rootFwd, result);            // rewritten to an absolute path under root
        Assert.Contains("bank.csv", result);
        Assert.DoesNotContain("'bank.csv'", result); // bare relative literal was replaced
    }

    // ── Path validation ──

    [Fact]
    public void RejectsPathOutsideRoot() =>
        Assert.Throws<SqlGuardException>(() =>
            _guard.Guard("SELECT * FROM read_csv_auto('/etc/passwd')"));

    [Fact]
    public void RejectsTraversal() =>
        Assert.Throws<SqlGuardException>(() =>
            _guard.Guard($"SELECT * FROM read_csv_auto('{_root}/../outside.csv')"));

    [Fact]
    public void RejectsUncPathOutsideRoot() =>
        Assert.Throws<SqlGuardException>(() =>
            _guard.Guard("SELECT * FROM read_csv_auto('\\\\server\\share\\file.csv')"));

    [Fact]
    public void OutputSqlIsGuardedSql()
    {
        var sql = "SELECT 1 AS x FROM selected_range";
        var result = _guard.Guard(sql);
        // The returned SQL is what gets executed — must include the LIMIT enforcement
        Assert.Contains("LIMIT", result, StringComparison.OrdinalIgnoreCase);
    }

    // ── Phase 2 (T-212): read_xlsx / read_parquet / multi-source / rejected functions ──

    [Fact]
    public void AcceptsReadXlsxUnderRoot()
    {
        var file = Path.Combine(_root, "ledger.xlsx");
        var result = _guard.Guard($"SELECT * FROM read_xlsx('{file}')");
        Assert.NotNull(result);
    }

    [Fact]
    public void AcceptsReadXlsxWithSheetArg()
    {
        var file = Path.Combine(_root, "ledger.xlsx");
        var result = _guard.Guard($"SELECT * FROM read_xlsx('{file}', sheet='Sheet1')");
        Assert.NotNull(result);
    }

    [Fact]
    public void RejectsReadXlsxOutsideRoot() =>
        Assert.Throws<SqlGuardException>(() =>
            _guard.Guard("SELECT * FROM read_xlsx('C:/Windows/secret.xlsx')"));

    [Fact]
    public void AcceptsReadParquetUnderRoot()
    {
        var file = Path.Combine(_root, "data.parquet");
        Assert.NotNull(_guard.Guard($"SELECT * FROM read_parquet('{file}')"));
    }

    [Theory]
    [InlineData("SELECT * FROM read_json('data.json')")]
    [InlineData("SELECT * FROM read_json_auto('data.json')")]
    [InlineData("SELECT * FROM read_ndjson('data.json')")]
    public void RejectsDisallowedReadFunctions(string sql) =>
        Assert.Throws<SqlGuardException>(() => _guard.Guard(sql));

    [Fact]
    public void AcceptsMultiSourceCteJoinUnderRoot()
    {
        File.WriteAllText(Path.Combine(_root, "ledger.csv"), "reference,amount\nR1,1");
        File.WriteAllText(Path.Combine(_root, "bank.csv"), "reference,amount\nR1,1");
        var sql = """
            WITH l AS (SELECT * FROM read_csv_auto('ledger.csv')),
                 b AS (SELECT * FROM read_csv_auto('bank.csv'))
            SELECT l.reference FROM l JOIN b ON l.reference = b.reference
            """;
        var result = _guard.Guard(sql);
        // both relative paths rewritten under root
        Assert.Contains(_root.Replace('\\', '/'), result);
    }

    [Fact]
    public void RejectsJoinWithOnePathOutsideRoot()
    {
        File.WriteAllText(Path.Combine(_root, "ledger.csv"), "reference\nR1");
        var sql = """
            SELECT l.reference
            FROM read_csv_auto('ledger.csv') l
            JOIN read_csv_auto('/etc/passwd') b ON l.reference = b.reference
            """;
        Assert.Throws<SqlGuardException>(() => _guard.Guard(sql));
    }

    [Fact]
    public void RejectsRemoteUriPath() =>
        Assert.Throws<SqlGuardException>(() =>
            _guard.Guard("SELECT * FROM read_parquet('s3://bucket/data.parquet')"));
}
