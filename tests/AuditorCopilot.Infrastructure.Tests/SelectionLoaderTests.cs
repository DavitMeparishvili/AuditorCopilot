using AuditorCopilot.Core.Models;
using AuditorCopilot.Infrastructure.DuckDb;
using DuckDB.NET.Data;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace AuditorCopilot.Infrastructure.Tests;

public sealed class SelectionLoaderTests : IDisposable
{
    readonly DuckDBConnection _conn;
    readonly SelectionLoader _loader = new(NullLogger<SelectionLoader>.Instance);

    public SelectionLoaderTests()
    {
        _conn = new DuckDBConnection("DataSource=:memory:");
        _conn.Open();
    }

    SelectionData MakeData(bool hasHeaders, object?[][] values) =>
        new("Test.xlsx", "Sheet1", "A1:D5", hasHeaders,
            values.Select(r => (IReadOnlyList<object?>)r.ToList()).ToList());

    [Fact]
    public void DetectsHeadersFromFirstRow()
    {
        var data = MakeData(true, [
            ["date", "reference", "vendor", "amount"],
            ["2024-01-01", "REF001", "Acme", "1500.00"],
            ["2024-01-02", "REF002", "Beta", "2300.00"]
        ]);
        var schema = _loader.Load(_conn, data);
        Assert.Equal(4, schema.Columns.Count);
        Assert.Contains(schema.Columns, c => c.Name == "date");
        Assert.Equal(2, schema.RowCount);
    }

    [Fact]
    public void InfersNumericColumnAt90Percent()
    {
        var data = MakeData(true, [
            ["amount"],
            ["100.00"], ["200.50"], ["300.00"], ["bad_value"], ["500.00"],
            ["600.00"], ["700.00"], ["800.00"], ["900.00"], ["1000.00"]
        ]);
        var schema = _loader.Load(_conn, data);
        var amtCol = schema.Columns.Single(c => c.Name == "amount");
        Assert.Equal("DECIMAL(28,2)", amtCol.InferredType);
        Assert.Equal(1, amtCol.UnparseableCount);
    }

    [Fact]
    public void VarcharColumnWhenBelowThreshold()
    {
        var data = MakeData(true, [
            ["code"],
            ["A100"], ["B200"], ["C300"], ["D400"], ["123.00"]
        ]);
        var schema = _loader.Load(_conn, data);
        var col = schema.Columns.Single(c => c.Name == "code");
        Assert.Equal("VARCHAR", col.InferredType);
    }

    [Fact]
    public void LoadsDecimalExactly()
    {
        var data = MakeData(true, [
            ["amount"],
            ["0.10"], ["0.20"]
        ]);
        _loader.Load(_conn, data);

        using var cmd = _conn.CreateCommand();
        cmd.CommandText = "SELECT SUM(CAST(amount AS DECIMAL(28,2))) FROM selected_range";
        var result = cmd.ExecuteScalar();
        Assert.Equal(0.30m, Convert.ToDecimal(result));
    }

    [Fact]
    public void FallsBackToColNamesWhenNoHeaders()
    {
        var data = MakeData(false, [
            ["2024-01-01", "REF001", "Acme", "1500.00"]
        ]);
        var schema = _loader.Load(_conn, data);
        Assert.Contains(schema.Columns, c => c.Name == "col_0");
    }

    [Fact]
    public void ColumnLetterMappingCorrect()
    {
        var data = MakeData(true, [
            ["a", "b", "c"],
            ["1", "2", "3"]
        ]);
        var schema = _loader.Load(_conn, data);
        // Range starts at A
        Assert.Equal("A", schema.Columns[0].ColumnLetter);
        Assert.Equal("B", schema.Columns[1].ColumnLetter);
        Assert.Equal("C", schema.Columns[2].ColumnLetter);
    }

    [Theory]
    [InlineData("1,234.56", 1234.56)]
    [InlineData("(1,234.56)", -1234.56)]
    [InlineData("1500.00", 1500.00)]
    [InlineData("-500.00", -500.00)]
    public void TryParseDecimalHandlesFormats(string input, double expected)
    {
        Assert.True(SelectionLoader.TryParseDecimal(input, out var val));
        Assert.Equal((decimal)expected, val);
    }

    [Fact]
    public void DateColumnTypedAsDateNotDecimal()
    {
        // Excel passes date cells as serial integers (e.g. 45294 = 2024-01-29).
        // The loader must NOT infer these as DECIMAL(28,2).
        var data = MakeData(true, [
            ["date", "reference", "amount"],
            ["45294", "REF001", "1500.00"],   // Excel serial for 2024-01-29
            ["45295", "REF002", "2300.00"]    // Excel serial for 2024-01-30
        ]);
        var schema = _loader.Load(_conn, data);
        var dateCol = schema.Columns.Single(c => c.Name == "date");
        Assert.Equal("DATE", dateCol.InferredType);

        using var cmd = _conn.CreateCommand();
        cmd.CommandText = "SELECT date FROM selected_range ORDER BY date";
        using var reader = cmd.ExecuteReader();
        reader.Read();
        var first = reader.GetValue(0);
        // DuckDB returns DATE as DateOnly or DateTime; just verify the year is 2024
        Assert.Contains("2024", first?.ToString() ?? "");
    }

    [Fact]
    public void DateColumnIsoStringStoredAsDate()
    {
        // ISO date strings must also be stored as DATE, not VARCHAR.
        var data = MakeData(true, [
            ["posting_date", "amount"],
            ["2024-01-29", "100.00"],
            ["2024-01-30", "200.00"]
        ]);
        var schema = _loader.Load(_conn, data);
        var dateCol = schema.Columns.Single(c => c.Name == "posting_date");
        Assert.Equal("DATE", dateCol.InferredType);

        using var cmd = _conn.CreateCommand();
        cmd.CommandText = "SELECT COUNT(*) FROM selected_range WHERE posting_date >= DATE '2024-01-30'";
        var count = Convert.ToInt64(cmd.ExecuteScalar());
        Assert.Equal(1L, count);
    }

    public void Dispose() => _conn.Dispose();
}
