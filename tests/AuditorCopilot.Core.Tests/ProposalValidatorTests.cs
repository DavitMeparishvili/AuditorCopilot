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
                    target = new { workbook = "WP.xlsx", sheet = "Recon", cell = "D45" },
                    value_kind = "value",
                    old_value = oldValue,
                    new_value = newValue,
                    reasoning = "Bank shows 4750 but ledger shows 5000",
                    citations = new[]
                    {
                        new { kind = "data", file = "bank.csv", full_path = "/root/bank.csv", sql, row_range = "row 19" }
                    }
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
    public void MissingCitationsRejected()
    {
        var json = JsonSerializer.Serialize(new
        {
            proposals = new[]
            {
                new
                {
                    proposal_id = "p1",
                    action = "update_cell",
                    target = new { workbook = "WP.xlsx", sheet = "Recon", cell = "D45" },
                    value_kind = "value",
                    old_value = "100",
                    new_value = "200",
                    reasoning = "test",
                    citations = Array.Empty<object>()
                }
            }
        });
        var (_, errors) = _validator.Validate(RunId, json, Schema(), []);
        Assert.Contains(errors, e => e.Code == "MISSING_CITATIONS");
    }

    [Fact]
    public void WrongWorkbookRejected()
    {
        var sql = "SELECT 1";
        var json = JsonSerializer.Serialize(new
        {
            proposals = new[]
            {
                new
                {
                    proposal_id = "p1",
                    action = "update_cell",
                    target = new { workbook = "OTHER.xlsx", sheet = "Recon", cell = "D45" },
                    value_kind = "value",
                    old_value = "100",
                    new_value = "200",
                    reasoning = "test",
                    citations = new[] { new { kind = "data", file = "bank.csv", full_path = "/f", sql, row_range = "1" } }
                }
            }
        });
        var (_, errors) = _validator.Validate(RunId, json, Schema(), TraceWith(sql));
        Assert.Contains(errors, e => e.Code == "TARGET_OUTSIDE_SELECTION");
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
                    target = new { workbook = "WP.xlsx", sheet = "Recon", cell = "D45" },
                    value_kind = "value",
                    old_value = "100",
                    new_value = "200",
                    reasoning = "test",
                    citations = new[] { new { kind = "data", file = "bank.csv", full_path = "/f", sql = differentSql, row_range = "1" } }
                }
            }
        });
        var (_, errors) = _validator.Validate(RunId, json, Schema(), TraceWith(sql)); // trace has different sql
        Assert.Contains(errors, e => e.Code == "CITATION_SQL_NOT_IN_TRACE");
    }

    [Fact]
    public void InvalidJsonReturnsError()
    {
        var (_, errors) = _validator.Validate(RunId, "not json", Schema(), []);
        Assert.NotEmpty(errors);
    }

    [Fact]
    public void UnqualifiedTargetRejected()
    {
        var json = JsonSerializer.Serialize(new
        {
            proposals = new[]
            {
                new
                {
                    proposal_id = "p1",
                    action = "update_cell",
                    target = new { workbook = "", sheet = "", cell = "" },
                    old_value = "1",
                    new_value = "2",
                    reasoning = "x",
                    citations = new[] { new { kind = "selection", sheet = "Recon", cells = "D45" } }
                }
            }
        });
        var (_, errors) = _validator.Validate(RunId, json, Schema(), []);
        Assert.Contains(errors, e => e.Code == "UNQUALIFIED_TARGET");
    }
}
