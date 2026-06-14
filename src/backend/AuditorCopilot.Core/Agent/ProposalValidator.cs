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

            proposals.Add(ParseProposal(id, runId, el, selectionSchema));
        }

        return (proposals, errors);
    }

    static List<ProposalValidationError> ValidateSingle(
        string id, JsonElement el, SelectionSchema schema, HashSet<string> executedSql, string runId)
    {
        var errs = new List<ProposalValidationError>();

        // Flat format: cell = A1 address; workbook+sheet injected from schema.
        if (!el.TryGetProperty("cell", out var cellEl) || string.IsNullOrWhiteSpace(cellEl.GetString()))
            errs.Add(new(id, "MISSING_CELL", "cell (A1 address) is required"));

        // sql is the citation — must match something actually executed this run.
        if (!el.TryGetProperty("sql", out var sqlEl) || string.IsNullOrWhiteSpace(sqlEl.GetString()))
        {
            errs.Add(new(id, "MISSING_SQL", "sql (the query that found this discrepancy) is required"));
        }
        else
        {
            var sql = sqlEl.GetString()!;
            if (!executedSql.Contains(sql))
                errs.Add(new(id, "CITATION_SQL_NOT_IN_TRACE", "sql was not executed in this run"));
        }

        if (!el.TryGetProperty("old_value", out var oldEl) || string.IsNullOrEmpty(oldEl.GetString()))
            errs.Add(new(id, "MISSING_OLD_VALUE", "old_value is required"));

        if (!el.TryGetProperty("new_value", out _))
            errs.Add(new(id, "MISSING_NEW_VALUE", "new_value is required"));

        if (!el.TryGetProperty("reasoning", out var reasonEl) || string.IsNullOrEmpty(reasonEl.GetString()))
            errs.Add(new(id, "MISSING_REASONING", "reasoning is required"));

        return errs;
    }

    static Proposal ParseProposal(string id, string runId, JsonElement el, SelectionSchema schema)
    {
        var cell = el.TryGetProperty("cell", out var cellEl) ? cellEl.GetString() ?? "" : "";
        var target = new ProposalTarget(schema.Workbook, schema.Sheet, cell);

        var sql = el.TryGetProperty("sql", out var sqlEl) ? sqlEl.GetString() ?? "" : "";
        var citations = new List<Citation>
        {
            new("data", Data: new CitationData("", "", sql, ""))
        };

        return new Proposal(
            id, runId,
            "update_cell",
            target,
            "value",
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
