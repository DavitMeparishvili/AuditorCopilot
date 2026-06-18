using System.Text.Json;
using AuditorCopilot.Core.Agent;
using AuditorCopilot.Core.Models;
using Microsoft.Extensions.Logging.Abstractions;

namespace AuditorCopilot.Core.Tests;

public sealed class ProposalValidatorTests
{
    readonly ProposalValidator _validator = new(NullLogger<ProposalValidator>.Instance);

    const string RunId = "run-test-1";

    SelectionSchema Schema(string wb = "WP.xlsx", string sh = "Recon") =>
        new(
            [new ColumnInfo("amount", "Amount", "D", "DECIMAL(28,2)", 0)],
            100, "A1:D120", sh, wb);

    IReadOnlyList<ToolCallTrace> TraceWith(string sql) =>
        [new ToolCallTrace("call-1", "execute_ledger_query",
            JsonSerializer.Serialize(new { sql, purpose = "test" }),
            "{}",
            50)];

    // Flat emit_proposals schema: cell (A1) + sql at top level; workbook/sheet injected from selection schema.
    string ValidJson(string proposalId = "p1", string oldValue = "5000.00",
        string newValue = "4750.00", string sql = "SELECT 1 FROM selected_range") =>
        JsonSerializer.Serialize(new
        {
            proposals = new[]
            {
                new
                {
                    proposal_id = proposalId,
                    action = "update_cell",
                    cell = "D45",
                    value_kind = "value",
                    old_value = oldValue,
                    new_value = newValue,
                    reasoning = "Bank shows 4750 but ledger shows 5000",
                    sql
                }
            }
        });

    [Fact]
    public void ValidProposalPasses()
    {
        var sql = "SELECT 1 FROM selected_range";
        var json = ValidJson(sql: sql);
        var (proposals, errors) = _validator.Validate(RunId, json, Schema(), TraceWith(sql));
        Assert.Empty(errors);
        Assert.Single(proposals);
    }

    [Fact]
    public void MissingSqlRejected()
    {
        // In the flat schema the cited sql IS the citation; omitting it must be rejected.
        var json = JsonSerializer.Serialize(new
        {
            proposals = new[]
            {
                new
                {
                    proposal_id = "p1",
                    action = "update_cell",
                    cell = "D45",
                    value_kind = "value",
                    old_value = "100",
                    new_value = "200",
                    reasoning = "test"
                }
            }
        });
        var (_, errors) = _validator.Validate(RunId, json, Schema(), []);
        Assert.Contains(errors, e => e.Code == "MISSING_SQL");
    }

    [Fact]
    public void CitedSqlNotInTraceRejected()
    {
        var sql = "SELECT 99 FROM selected_range";
        var differentSql = "SELECT 1 FROM selected_range"; // different from what was actually executed
        var json = JsonSerializer.Serialize(new
        {
            proposals = new[]
            {
                new
                {
                    proposal_id = "p1",
                    action = "update_cell",
                    cell = "D45",
                    value_kind = "value",
                    old_value = "100",
                    new_value = "200",
                    reasoning = "test",
                    sql = differentSql
                }
            }
        });
        var (_, errors) = _validator.Validate(RunId, json, Schema(), TraceWith(sql)); // trace has different sql
        Assert.Contains(errors, e => e.Code == "CITATION_SQL_NOT_IN_TRACE");
    }

    [Fact]
    public void FuzzyProposalBelowThresholdRejected()
    {
        // Default threshold is 0.80; a 0.50 fuzzy proposal must be rejected so it never reaches the UI.
        var sql = "SELECT 1 FROM selected_range";
        var json = JsonSerializer.Serialize(new
        {
            proposals = new[]
            {
                new
                {
                    proposal_id = "p1",
                    action = "update_cell",
                    cell = "D45",
                    value_kind = "value",
                    old_value = "100",
                    new_value = "200",
                    reasoning = "fuzzy match",
                    sql,
                    match_confidence = 0.50,
                    matched_on = "vendor"
                }
            }
        });
        var (_, errors) = _validator.Validate(RunId, json, Schema(), TraceWith(sql));
        Assert.Contains(errors, e => e.Code == "FUZZY_BELOW_THRESHOLD");
    }

    [Fact]
    public void FuzzyProposalAboveThresholdCarriesConfidence()
    {
        var sql = "SELECT 1 FROM selected_range";
        var json = JsonSerializer.Serialize(new
        {
            proposals = new[]
            {
                new
                {
                    proposal_id = "p1", action = "update_cell", cell = "D45", value_kind = "value",
                    old_value = "100", new_value = "200", reasoning = "fuzzy match", sql,
                    match_confidence = 0.87, matched_on = "vendor"
                }
            }
        });
        var (proposals, errors) = _validator.Validate(RunId, json, Schema(), TraceWith(sql));
        Assert.Empty(errors);
        Assert.Equal(0.87, proposals[0].Citations[0].Data!.MatchConfidence);
        Assert.Equal("vendor", proposals[0].Citations[0].Data!.MatchedOn);
    }

    [Fact]
    public void InvalidJsonReturnsError()
    {
        var (_, errors) = _validator.Validate(RunId, "not json", Schema(), []);
        Assert.NotEmpty(errors);
    }

    [Fact]
    public void MissingCellRejected()
    {
        // Flat schema injects workbook/sheet from the selection schema; a blank cell is the
        // remaining way to under-qualify a target and must be rejected.
        var sql = "SELECT 1 FROM selected_range";
        var json = JsonSerializer.Serialize(new
        {
            proposals = new[]
            {
                new
                {
                    proposal_id = "p1",
                    action = "update_cell",
                    cell = "",
                    value_kind = "value",
                    old_value = "1",
                    new_value = "2",
                    reasoning = "x",
                    sql
                }
            }
        });
        var (_, errors) = _validator.Validate(RunId, json, Schema(), TraceWith(sql));
        Assert.Contains(errors, e => e.Code == "MISSING_CELL");
    }
}
