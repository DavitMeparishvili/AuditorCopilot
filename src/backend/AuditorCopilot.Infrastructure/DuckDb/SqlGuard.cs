using AuditorCopilot.Core.Models;

namespace AuditorCopilot.Infrastructure.DuckDb;

/// <summary>
/// Guards SQL before it reaches DuckDB. Returns the rewritten SQL (with LIMIT enforced).
/// All rules are individually testable via the thrown SqlGuardException.
/// </summary>
public sealed class SqlGuard(string engagementRootPath, int rowCap = 100_000)
{
    static readonly HashSet<string> BlockedKeywords = new(StringComparer.OrdinalIgnoreCase)
    {
        "INSERT", "UPDATE", "DELETE", "DROP", "CREATE", "ALTER", "TRUNCATE",
        "ATTACH", "DETACH", "INSTALL", "LOAD", "COPY", "EXPORT", "IMPORT",
        "PRAGMA", "VACUUM", "CHECKPOINT"
    };

    static readonly HashSet<string> AllowedTableFunctions = new(StringComparer.OrdinalIgnoreCase)
    {
        "read_csv_auto", "read_csv"
    };

    readonly string _root = Path.GetFullPath(engagementRootPath)
        .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)
        + Path.DirectorySeparatorChar;

    public string Guard(string sql)
    {
        if (string.IsNullOrWhiteSpace(sql))
            throw new SqlGuardException("SQL must not be empty");

        // Normalize: trim surrounding whitespace and strip trailing semicolon(s).
        // A trailing ';' is valid single-statement SQL and common in LLM output;
        // stripping it here keeps a genuine second statement (internal ';' with
        // content after it) detectable below, and lets EnforceLimit append cleanly.
        sql = sql.Trim();
        while (sql.EndsWith(';'))
            sql = sql[..^1].TrimEnd();

        // Rule 1: reject multiple statements (simple heuristic — semicolon outside quotes)
        if (CountStatementsOutsideQuotes(sql) > 1)
            throw new SqlGuardException("Only a single SELECT statement is allowed");

        var upper = sql.TrimStart();

        // Rule 1: must be a SELECT
        if (!upper.StartsWith("SELECT", StringComparison.OrdinalIgnoreCase) &&
            !upper.StartsWith("WITH", StringComparison.OrdinalIgnoreCase))
            throw new SqlGuardException("Only SELECT (or WITH ... SELECT) statements are allowed");

        // Rule 1: blocked keywords as statement starters or after semicolons
        foreach (var kw in BlockedKeywords)
        {
            if (ContainsBlockedKeywordAsToken(sql, kw))
                throw new SqlGuardException($"Keyword '{kw}' is not allowed");
        }

        // Rule 2 + 3: extract file paths from read_csv_auto / read_csv, validate them,
        // and rewrite relative paths to their engagement-root-anchored absolute form so
        // DuckDB reads the intended file regardless of the process working directory.
        foreach (var path in ExtractFilePaths(sql))
        {
            var resolved = ValidateFilePath(path);
            if (resolved != null)
                sql = sql.Replace("'" + path + "'", "'" + resolved + "'")
                         .Replace("\"" + path + "\"", "\"" + resolved + "\"");
        }

        // Rule 5: validate table references (only selected_range and guarded file reads)
        // (covered by file-path validation for external refs; selected_range is always allowed)

        // Rule 4: enforce row cap
        sql = EnforceLimit(sql, rowCap);

        return sql;
    }

    /// <summary>
    /// Validates a file path is inside the engagement root. Returns the rewritten
    /// absolute path (forward-slashed) when the input was relative — so the caller
    /// can substitute it into the SQL — or null when the path is left unchanged
    /// (already-absolute or UNC paths pass through after validation).
    /// </summary>
    string? ValidateFilePath(string rawPath)
    {
        // Reject UNC paths not under root
        if (rawPath.StartsWith(@"\\", StringComparison.Ordinal) || rawPath.StartsWith("//", StringComparison.Ordinal))
        {
            var full = Path.GetFullPath(rawPath);
            AssertUnderRoot(full, rawPath);
            return null;
        }

        // Reject traversal
        if (rawPath.Contains("..", StringComparison.Ordinal))
            throw new SqlGuardException($"Path traversal detected in: {rawPath}");

        if (Path.IsPathRooted(rawPath))
        {
            // Absolute path — validate and leave as-is.
            var canonical = Path.GetFullPath(rawPath);
            AssertUnderRoot(canonical, rawPath);
            return null;
        }

        // Relative path — anchor to the engagement root, validate, and rewrite.
        var rootDir = _root.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        var resolved = Path.GetFullPath(rawPath, rootDir);
        AssertUnderRoot(resolved, rawPath);
        return resolved.Replace('\\', '/');
    }

    void AssertUnderRoot(string canonical, string original)
    {
        // Ordinal ignore-case on Windows; ordinal on Unix
        var comparison = OperatingSystem.IsWindows()
            ? StringComparison.OrdinalIgnoreCase
            : StringComparison.Ordinal;

        if (!canonical.StartsWith(_root, comparison))
            throw new SqlGuardException($"File path '{original}' is outside the engagement root");
    }

    static IEnumerable<string> ExtractFilePaths(string sql)
    {
        // Extract string literals after read_csv_auto or read_csv
        var i = 0;
        while (i < sql.Length)
        {
            var idx = IndexOfAnyFunction(sql, i, out var fnLen);
            if (idx < 0) break;

            // advance past function name + '('
            var pos = idx + fnLen;
            while (pos < sql.Length && sql[pos] == ' ') pos++;
            if (pos >= sql.Length || sql[pos] != '(') { i = idx + fnLen; continue; }
            pos++; // skip '('
            while (pos < sql.Length && sql[pos] == ' ') pos++;

            // read string literal
            if (pos < sql.Length && (sql[pos] == '\'' || sql[pos] == '"'))
            {
                var quote = sql[pos++];
                var sb = new System.Text.StringBuilder();
                while (pos < sql.Length && sql[pos] != quote) sb.Append(sql[pos++]);
                yield return sb.ToString();
            }

            i = idx + fnLen;
        }
    }

    static int IndexOfAnyFunction(string sql, int start, out int len)
    {
        foreach (var fn in AllowedTableFunctions)
        {
            var idx = sql.IndexOf(fn, start, StringComparison.OrdinalIgnoreCase);
            if (idx >= 0) { len = fn.Length; return idx; }
        }
        len = 0;
        return -1;
    }

    static string EnforceLimit(string sql, int cap)
    {
        // Find existing LIMIT clause (case-insensitive, outside quotes)
        var limitIdx = FindLimitClause(sql, out var existingLimit);
        if (limitIdx < 0)
        {
            // No LIMIT — append one
            return sql.TrimEnd(';') + $" LIMIT {cap}";
        }
        if (existingLimit > cap)
        {
            // Lower the existing LIMIT
            return sql[..limitIdx] + $"LIMIT {cap}" + sql[(limitIdx + GetLimitClauseLength(sql, limitIdx))..];
        }
        return sql;
    }

    static int FindLimitClause(string sql, out int existingLimit)
    {
        existingLimit = 0;
        var inString = false;
        char stringChar = '\0';
        for (var i = 0; i < sql.Length - 5; i++)
        {
            if (!inString && (sql[i] == '\'' || sql[i] == '"')) { inString = true; stringChar = sql[i]; continue; }
            if (inString && sql[i] == stringChar) { inString = false; continue; }
            if (inString) continue;

            if (string.Compare(sql, i, "LIMIT", 0, 5, StringComparison.OrdinalIgnoreCase) == 0 &&
                (i == 0 || !char.IsLetterOrDigit(sql[i - 1])))
            {
                var j = i + 5;
                while (j < sql.Length && sql[j] == ' ') j++;
                var numStart = j;
                while (j < sql.Length && char.IsDigit(sql[j])) j++;
                if (int.TryParse(sql[numStart..j], out existingLimit))
                    return i;
            }
        }
        return -1;
    }

    static int GetLimitClauseLength(string sql, int limitIdx)
    {
        var i = limitIdx + 5; // skip "LIMIT"
        while (i < sql.Length && sql[i] == ' ') i++;
        while (i < sql.Length && char.IsDigit(sql[i])) i++;
        return i - limitIdx;
    }

    static bool ContainsBlockedKeywordAsToken(string sql, string keyword)
    {
        var i = 0;
        while (i < sql.Length)
        {
            var idx = sql.IndexOf(keyword, i, StringComparison.OrdinalIgnoreCase);
            if (idx < 0) return false;
            var before = idx == 0 || !char.IsLetterOrDigit(sql[idx - 1]);
            var after = idx + keyword.Length >= sql.Length || !char.IsLetterOrDigit(sql[idx + keyword.Length]);
            if (before && after) return true;
            i = idx + 1;
        }
        return false;
    }

    static int CountStatementsOutsideQuotes(string sql)
    {
        var count = 1;
        var inString = false;
        char stringChar = '\0';
        for (var i = 0; i < sql.Length; i++)
        {
            if (!inString && (sql[i] == '\'' || sql[i] == '"')) { inString = true; stringChar = sql[i]; continue; }
            if (inString && sql[i] == stringChar) { inString = false; continue; }
            if (inString) continue;
            if (sql[i] == ';') count++;
        }
        return count;
    }
}
