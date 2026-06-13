using System.Text.Json;
using AuditorCopilot.Core.Models;
using Microsoft.Extensions.Logging;

namespace AuditorCopilot.Core.Agent;

public sealed class ProposalValidator(ILogger<ProposalValidator> logger) : IProposalValidator
{
    public (IReadOnlyList<Proposal> Proposals, IReadOnlyList<ProposalValidationError> Errors) Validate(
        string runId,
        string emitProposalsArgumentsJson,
        SelectionSchema selectionSchema,
        IReadOnlyList<ToolCallTrace> runTrace)
    {
        var errors = new List<ProposalValidationError>();
        var proposals = new List<Proposal>();

        JsonElement root;
        try
        {
            root = JsonDocument.Parse(emitProposalsArgumentsJson).RootElement;
        }
        catch (Exception ex)
        {
            logger.LogWarning("Failed to parse emit_proposals JSON: {Msg}", ex.Message);
            errors.Add(new("_", "INVALID_JSON", "Could not parse proposals JSON"));
            return (proposals, errors);
        }

        if (!root.TryGetProperty("proposals", out var proposalsEl) || proposalsEl.ValueKind != JsonValueKind.Array)
        {
            errors.Add(new("_", "MISSING_PROPOSALS", "Top-level 'proposals' array is required"));
            return (proposals, errors);
        }

        // Collect SQL that was actually executed in this run
        var executedSql = new HashSet<string>(
            runTrace.Select(t => t.ArgumentsJson)
                .SelectMany(j => ExtractSqlFromArgs(j)),
            StringComparer.Ordinal);

        foreach (var el in proposalsEl.EnumerateArray())
        {
            var id = el.TryGetProperty("proposal_id", out var pidEl) ? pidEl.GetString() ?? "" : Guid.NewGuid().ToString();
            var errs = ValidateSingle(id, el, selectionSchema, executedSql, runId);
            if (errs.Count > 0)
            {
                errors.AddRange(errs);
                continue;
            }

            proposals.Add(ParseProposal(id, runId, el));
        }

        return (proposals, errors);
    }

    static List<ProposalValidationError> ValidateSingle(
        string id, JsonElement el, SelectionSchema schema, HashSet<string> executedSql, string runId)
    {
        var errs = new List<ProposalValidationError>();

        // action must be update_cell
        if (!el.TryGetProperty("action", out var actionEl) || actionEl.GetString() != "update_cell")
            errs.Add(new(id, "INVALID_ACTION", "Only 'update_cell' is supported in Phase 1"));

        // target must be fully qualified and inside selection
        if (!el.TryGetProperty("target", out var targetEl))
        {
            errs.Add(new(id, "MISSING_TARGET", "target is required"));
        }
        else
        {
            var wb = targetEl.TryGetProperty("workbook", out var wbEl) ? wbEl.GetString() : null;
            var sh = targetEl.TryGetProperty("sheet", out var shEl) ? shEl.GetString() : null;
            var cell = targetEl.TryGetProperty("cell", out var cellEl) ? cellEl.GetString() : null;

            if (string.IsNullOrWhiteSpace(wb) || string.IsNullOrWhiteSpace(sh) || string.IsNullOrWhiteSpace(cell))
                errs.Add(new(id, "UNQUALIFIED_TARGET", "target.workbook, target.sheet, and target.cell are required"));
            else if (!string.Equals(wb, schema.Workbook, StringComparison.OrdinalIgnoreCase) ||
                     !string.Equals(sh, schema.Sheet, StringComparison.OrdinalIgnoreCase))
                errs.Add(new(id, "TARGET_OUTSIDE_SELECTION", "target must be within the captured selection's workbook and sheet"));
        }

        // citations >= 1
        if (!el.TryGetProperty("citations", out var citsEl) || citsEl.ValueKind != JsonValueKind.Array || citsEl.GetArrayLength() == 0)
        {
            errs.Add(new(id, "MISSING_CITATIONS", "At least one citation is required"));
        }
        else
        {
            // Each data citation's SQL must be one the run actually executed
            foreach (var cit in citsEl.EnumerateArray())
            {
                var kind = cit.TryGetProperty("kind", out var kindEl) ? kindEl.GetString() : null;
                if (kind == "data" && cit.TryGetProperty("sql", out var sqlEl))
                {
                    var sql = sqlEl.GetString() ?? "";
                    if (!executedSql.Contains(sql))
                        errs.Add(new(id, "CITATION_SQL_NOT_IN_TRACE", $"Cited SQL was not executed in this run"));
                }
            }
        }

        // old_value must be present (backend verifies against snapshot at write time via approveWrite)
        if (!el.TryGetProperty("old_value", out var oldEl) || string.IsNullOrEmpty(oldEl.GetString()))
            errs.Add(new(id, "MISSING_OLD_VALUE", "old_value is required"));

        // new_value and reasoning required
        if (!el.TryGetProperty("new_value", out _))
            errs.Add(new(id, "MISSING_NEW_VALUE", "new_value is required"));
        if (!el.TryGetProperty("reasoning", out var reasonEl) || string.IsNullOrEmpty(reasonEl.GetString()))
            errs.Add(new(id, "MISSING_REASONING", "reasoning is required"));

        return errs;
    }

    static Proposal ParseProposal(string id, string runId, JsonElement el)
    {
        var targetEl = el.GetProperty("target");
        var target = new ProposalTarget(
            targetEl.GetProperty("workbook").GetString()!,
            targetEl.GetProperty("sheet").GetString()!,
            targetEl.GetProperty("cell").GetString()!);

        var citations = new List<Citation>();
        if (el.TryGetProperty("citations", out var citsEl))
        {
            foreach (var cit in citsEl.EnumerateArray())
            {
                var kind = cit.TryGetProperty("kind", out var kEl) ? kEl.GetString() ?? "data" : "data";
                if (kind == "data")
                    citations.Add(new Citation("data", Data: new CitationData(
                        cit.TryGetProperty("file", out var fEl) ? fEl.GetString() ?? "" : "",
                        cit.TryGetProperty("full_path", out var fpEl) ? fpEl.GetString() ?? "" : "",
                        cit.TryGetProperty("sql", out var sqlEl) ? sqlEl.GetString() ?? "" : "",
                        cit.TryGetProperty("row_range", out var rrEl) ? rrEl.GetString() ?? "" : "")));
                else if (kind == "selection")
                    citations.Add(new Citation("selection", Selection: new CitationSelection(
                        cit.TryGetProperty("sheet", out var shEl) ? shEl.GetString() ?? "" : "",
                        cit.TryGetProperty("cells", out var cEl) ? cEl.GetString() ?? "" : "")));
            }
        }

        return new Proposal(
            id, runId,
            el.TryGetProperty("action", out var actEl) ? actEl.GetString() ?? "update_cell" : "update_cell",
            target,
            el.TryGetProperty("value_kind", out var vkEl) ? vkEl.GetString() ?? "value" : "value",
            el.TryGetProperty("old_value", out var ovEl) ? ovEl.GetString() ?? "" : "",
            el.TryGetProperty("new_value", out var nvEl) ? nvEl.GetString() ?? "" : "",
            el.TryGetProperty("reasoning", out var rEl) ? rEl.GetString() ?? "" : "",
            citations);
    }

    static IEnumerable<string> ExtractSqlFromArgs(string argsJson)
    {
        string? sql = null;
        try
        {
            var el = JsonDocument.Parse(argsJson).RootElement;
            if (el.TryGetProperty("sql", out var sqlEl))
                sql = sqlEl.GetString();
        }
        catch { /* ignore */ }
        if (sql != null) yield return sql;
    }
}
