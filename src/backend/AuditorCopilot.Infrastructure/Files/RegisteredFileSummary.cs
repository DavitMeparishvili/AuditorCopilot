using System.Text;

namespace AuditorCopilot.Infrastructure.Files;

/// <summary>
/// Builds the registered-file summary block injected into the Phase 2 system prompt (§4.4),
/// giving the model exact canonical paths and column schemas so it never guesses a path.
/// </summary>
public static class RegisteredFileSummary
{
    public static string Build(IReadOnlyList<SourceFileRecord> files)
    {
        if (files.Count == 0)
            return "No source files are registered for this engagement yet.";

        var sb = new StringBuilder();
        sb.AppendLine("Registered files for this engagement:");
        foreach (var f in files)
        {
            sb.AppendLine($"- {f.FileName} [kind: {f.Kind}] path: \"{f.FilePath}\"");
            var cols = string.Join(", ", f.SchemaColumns.Select(c => $"{c.Name} ({c.DuckDbType})"));
            sb.AppendLine($"  Columns: {cols}");
            if (f.RowCount.HasValue)
                sb.AppendLine($"  ~{f.RowCount.Value} rows");
            if (f.IsStale)
                sb.AppendLine("  ⚠ STALE — file changed since registration; re-register to refresh.");
        }
        return sb.ToString().TrimEnd();
    }
}
