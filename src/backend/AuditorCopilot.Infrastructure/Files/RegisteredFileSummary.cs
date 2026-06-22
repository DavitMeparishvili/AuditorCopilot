using System.Text;
using AuditorCopilot.Core.LetterGeneration;

namespace AuditorCopilot.Infrastructure.Files;

/// <summary>
/// Builds the registered-file summary block injected into the agent system prompt (§4.4, §4.1 Phase 3).
/// Template files render their binding plan (Phase 3.5) or placeholder list (legacy).
/// Structured files render column schemas.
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
            // The id is required verbatim for tool arguments that reference a file.
            sb.AppendLine($"  id: {f.Id}");

            if (string.Equals(f.Kind, "template", StringComparison.OrdinalIgnoreCase))
            {
                var bindings = f.Bindings;
                if (bindings is not null && bindings.HasAnyBound)
                {
                    // Phase 3.5: show binding plan so the agent knows fields are resolver-driven.
                    sb.AppendLine($"  Fields (binding-driven): {bindings.ToPromptSummary()}");

                    var unboundNames = bindings.Fields
                        .Where(b => b.Source == BindingSource.Unbound)
                        .Select(b => b.Name)
                        .OrderBy(n => n)
                        .ToList();
                    if (unboundNames.Count > 0)
                        sb.AppendLine($"  ⚠ UNBOUND fields (must bind before generating): {string.Join(", ", unboundNames)}");

                    if (bindings.DataSource is not null)
                        sb.AppendLine($"  Data source: file id {bindings.DataSource.FileId}" +
                            (bindings.DataSource.Filter is not null ? $" (filter: {bindings.DataSource.Filter})" : ""));
                }
                else
                {
                    // Legacy / all-Unbound: show placeholder names and prompt auditor to bind.
                    var names = f.SchemaColumns.Select(c => c.Name).OrderBy(n => n);
                    sb.AppendLine($"  Required merge fields: {string.Join(", ", names)}");
                    if (bindings is not null && f.SchemaColumns.Count > 0)
                        sb.AppendLine("  ⚠ No bindings configured — open Template Parameters panel to bind fields before generating.");
                }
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
