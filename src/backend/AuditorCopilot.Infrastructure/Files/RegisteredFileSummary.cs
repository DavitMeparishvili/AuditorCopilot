using System.Text;

namespace AuditorCopilot.Infrastructure.Files;

/// <summary>
/// Builds the registered-file summary block injected into the agent system prompt (§4.4, §4.1 Phase 3).
/// Template files render their placeholder list; structured files render column schemas.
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
            // The id is required verbatim for tool arguments that reference a file (e.g.
            // generate_confirmation_letters.template_file_id). Use SQL on the path, ids on the tool.
            sb.AppendLine($"  id: {f.Id}");

            if (string.Equals(f.Kind, "template", StringComparison.OrdinalIgnoreCase))
            {
                // Render placeholder names for the model, sorted for readability.
                var names = f.SchemaColumns.Select(c => c.Name).OrderBy(n => n);
                sb.AppendLine($"  Required merge fields: {string.Join(", ", names)}");
            }
            else
            {
                var cols = string.Join(", ", f.SchemaColumns.Select(c => $"{c.Name} ({c.DuckDbType})"));
                sb.AppendLine($"  Columns: {cols}");
                if (f.RowCount.HasValue)
                    sb.AppendLine($"  ~{f.RowCount.Value} rows");
            }

            if (f.IsStale)
                sb.AppendLine("  ⚠ STALE — file changed since registration; re-register to refresh.");
        }
        return sb.ToString().TrimEnd();
    }
}
