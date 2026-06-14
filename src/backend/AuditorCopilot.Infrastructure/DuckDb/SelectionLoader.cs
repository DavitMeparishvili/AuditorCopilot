using System.Text;
using AuditorCopilot.Core.Models;
using DuckDB.NET.Data;
using Microsoft.Extensions.Logging;
using CoreColumnInfo = AuditorCopilot.Core.Models.ColumnInfo;

namespace AuditorCopilot.Infrastructure.DuckDb;

public sealed class SelectionLoader(ILogger<SelectionLoader> logger)
{
    const double NumericThreshold = 0.90;

    /// <summary>
    /// Loads selection data into the provided DuckDB connection as table 'selected_range'.
    /// Returns the schema inferred from the data.
    /// </summary>
    public SelectionSchema Load(DuckDBConnection conn, SelectionData selection)
    {
        var values = selection.Values;
        if (values.Count == 0)
            return new SelectionSchema([], 0, selection.RangeA1, selection.Sheet, selection.Workbook);

        bool hasHeaders = selection.HasHeaders;
        IReadOnlyList<object?> headerRow = hasHeaders && values.Count > 0
            ? values[0]
            : [];
        var dataRows = hasHeaders ? values.Skip(1).ToList() : values.ToList();

        int colCount = values.Max(r => r.Count);
        var headers = BuildHeaders(headerRow, colCount, hasHeaders);
        var colLetters = BuildColumnLetters(selection.RangeA1, colCount);

        // Infer column types
        var columnInfos = new List<CoreColumnInfo>();
        var isNumeric = new bool[colCount];
        var unparseableCounts = new int[colCount];

        for (var c = 0; c < colCount; c++)
        {
            int total = 0, parsed = 0;
            foreach (var row in dataRows)
            {
                if (c >= row.Count) continue;
                var cell = row[c];
                if (cell == null || string.IsNullOrWhiteSpace(cell.ToString())) continue;
                total++;
                if (TryParseDecimal(cell.ToString()!, out _)) parsed++;
            }
            isNumeric[c] = total > 0 && (double)parsed / total >= NumericThreshold;

            // Count unparseables in numeric columns
            if (isNumeric[c])
            {
                foreach (var row in dataRows)
                {
                    if (c >= row.Count) continue;
                    var cell = row[c];
                    if (cell == null || string.IsNullOrWhiteSpace(cell.ToString())) continue;
                    if (!TryParseDecimal(cell.ToString()!, out _)) unparseableCounts[c]++;
                }
            }

            columnInfos.Add(new CoreColumnInfo(
                headers[c],
                hasHeaders && c < headerRow.Count ? headerRow[c]?.ToString() ?? headers[c] : headers[c],
                colLetters[c],
                isNumeric[c] ? "DECIMAL(28,2)" : "VARCHAR",
                unparseableCounts[c]));
        }

        // Compute the Excel row number for each data row so the agent can build cell addresses.
        // e.g. range A1:D200 with headers → data row 0 is Excel row 2.
        int startRow = ParseStartRow(selection.RangeA1);
        int dataStartRow = startRow + (hasHeaders ? 1 : 0);

        // Create the table in DuckDB
        CreateTable(conn, "selected_range", columnInfos, dataRows, isNumeric, dataStartRow);

        logger.LogInformation("Loaded {RowCount} rows into selected_range ({ColCount} columns)",
            dataRows.Count, colCount);

        return new SelectionSchema(columnInfos, dataRows.Count, selection.RangeA1, selection.Sheet, selection.Workbook);
    }

    static void CreateTable(DuckDBConnection conn, string tableName, List<CoreColumnInfo> cols,
        List<IReadOnlyList<object?>> rows, bool[] isNumeric, int dataStartRow)
    {
        var sb = new StringBuilder();
        sb.Append($"CREATE OR REPLACE TABLE {tableName} (_row_num INTEGER, ");
        sb.Append(string.Join(", ", cols.Select(c => $"\"{c.Name}\" {c.InferredType}")));
        sb.Append(')');

        using var cmd = conn.CreateCommand();
        cmd.CommandText = sb.ToString();
        cmd.ExecuteNonQuery();

        if (rows.Count == 0) return;

        const int chunkSize = 1000;
        for (var start = 0; start < rows.Count; start += chunkSize)
        {
            var chunk = rows.Skip(start).Take(chunkSize).ToList();
            var insertSb = new StringBuilder($"INSERT INTO {tableName} VALUES ");
            var sep = "";
            for (var chunkIdx = 0; chunkIdx < chunk.Count; chunkIdx++)
            {
                var row = chunk[chunkIdx];
                var rowNum = dataStartRow + start + chunkIdx;
                insertSb.Append(sep).Append('(');
                insertSb.Append(rowNum); // _row_num first
                for (var c = 0; c < cols.Count; c++)
                {
                    insertSb.Append(',');
                    var cellVal = c < row.Count ? row[c] : null;
                    if (cellVal == null || string.IsNullOrWhiteSpace(cellVal.ToString()))
                    {
                        insertSb.Append("NULL");
                    }
                    else if (isNumeric[c])
                    {
                        if (TryParseDecimal(cellVal.ToString()!, out var dec))
                            insertSb.Append(dec.ToString(System.Globalization.CultureInfo.InvariantCulture));
                        else
                            insertSb.Append("NULL");
                    }
                    else
                    {
                        insertSb.Append('\'').Append(cellVal.ToString()!.Replace("'", "''")).Append('\'');
                    }
                }
                insertSb.Append(')');
                sep = ",";
            }

            using var insCmd = conn.CreateCommand();
            insCmd.CommandText = insertSb.ToString();
            insCmd.ExecuteNonQuery();
        }
    }

    static string[] BuildHeaders(IReadOnlyList<object?> headerRow, int colCount, bool hasHeaders)
    {
        var result = new string[colCount];
        for (var i = 0; i < colCount; i++)
        {
            var raw = hasHeaders && i < headerRow.Count ? headerRow[i]?.ToString() : null;
            result[i] = string.IsNullOrWhiteSpace(raw) ? $"col_{i}" : Sanitize(raw);
        }
        return result;
    }

    static string[] BuildColumnLetters(string rangeA1, int colCount)
    {
        // Parse start column from range like "B3:F120"
        var match = System.Text.RegularExpressions.Regex.Match(rangeA1, @"^([A-Za-z]+)");
        int startColIndex = 0;
        if (match.Success)
            startColIndex = ColumnLetterToIndex(match.Value);

        var letters = new string[colCount];
        for (var i = 0; i < colCount; i++)
            letters[i] = IndexToColumnLetter(startColIndex + i);
        return letters;
    }

    static int ColumnLetterToIndex(string letters)
    {
        int result = 0;
        foreach (var c in letters.ToUpperInvariant())
            result = result * 26 + (c - 'A' + 1);
        return result - 1;
    }

    static string IndexToColumnLetter(int index)
    {
        var result = "";
        index++;
        while (index > 0)
        {
            int rem = (index - 1) % 26;
            result = (char)('A' + rem) + result;
            index = (index - 1) / 26;
        }
        return result;
    }

    static int ParseStartRow(string rangeA1)
    {
        var m = System.Text.RegularExpressions.Regex.Match(rangeA1, @"[A-Za-z]+(\d+)");
        return m.Success && int.TryParse(m.Groups[1].Value, out var r) ? r : 1;
    }

    static string Sanitize(string header) =>
        System.Text.RegularExpressions.Regex.Replace(header.Trim(), @"[^\w]", "_").ToLowerInvariant();

    public static bool TryParseDecimal(string s, out decimal value)
    {
        // Handle accounting format: (1,234.56) → -1234.56
        var cleaned = s.Trim();
        bool negative = cleaned.StartsWith('(') && cleaned.EndsWith(')');
        if (negative) cleaned = cleaned[1..^1];
        cleaned = cleaned.Replace(",", "");

        if (decimal.TryParse(cleaned, System.Globalization.NumberStyles.Any,
            System.Globalization.CultureInfo.InvariantCulture, out value) ||
            decimal.TryParse(cleaned, System.Globalization.NumberStyles.Any,
            System.Globalization.CultureInfo.CurrentCulture, out value))
        {
            if (negative) value = -value;
            return true;
        }
        return false;
    }
}
