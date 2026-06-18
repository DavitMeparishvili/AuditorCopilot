using System.Globalization;
using System.Text.Json;
using AuditorCopilot.Backend.Hubs;
using AuditorCopilot.Core.Reconciliation;
using AuditorCopilot.Infrastructure.Audit;
using AuditorCopilot.Infrastructure.Files;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.SignalR;
using Microsoft.Extensions.Options;

namespace AuditorCopilot.Backend.Api;

[ApiController]
[Route("api/reconciliation")]
public sealed class ReconciliationController(
    TieOutEngine engine,
    AuditStore auditStore,
    SourceFileRegistry registry,
    IOptions<ReconciliationOptions> reconOptions,
    IHubContext<SessionHub> hub,
    ILogger<ReconciliationController> logger) : ControllerBase
{
    // Tie-out is a deterministic arithmetic check, NOT an agent run — it does not acquire the
    // run-lock and may run during an active run (§16.1, DoD 10).
    [HttpPost("tieout")]
    public async Task<IActionResult> TieOut([FromBody] TieOutRequest req)
    {
        if (req is null || string.IsNullOrWhiteSpace(req.RunId))
            return BadRequest(Error("VALIDATION", "run_id is required"));

        if (!auditStore.RunExists(req.RunId))
            return NotFound(Error("NOT_FOUND", "No run with that id"));

        var ledger = registry.Get(req.LedgerFileId ?? "");
        var bank = registry.Get(req.BankFileId ?? "");
        if (ledger is null || bank is null)
            return BadRequest(Error("VALIDATION", "ledger_file_id or bank_file_id is not a registered file"));

        decimal? wpTotal = null;
        if (!string.IsNullOrWhiteSpace(req.WpTotal))
        {
            if (!decimal.TryParse(req.WpTotal, NumberStyles.Number, CultureInfo.InvariantCulture, out var parsed))
                return BadRequest(Error("VALIDATION", "wp_total is not a valid decimal"));
            wpTotal = parsed;
        }

        var opts = reconOptions.Value;
        var config = new TieOutConfig(opts.RoundingTolerance, opts.MaterialityThreshold);
        var approved = auditStore.ReadApprovedProposals(req.RunId);

        TieOutResult result;
        try
        {
            result = await engine.RunAsync(
                ledger.FilePath.Replace('\\', '/'),
                bank.FilePath.Replace('\\', '/'),
                approved, wpTotal, config, HttpContext.RequestAborted);
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Tie-out failed for run {RunId}", req.RunId);
            return BadRequest(Error("TIEOUT_FAILED", ex.Message));
        }

        // Append a hash-chained run_tie_out audit entry (§4.7).
        auditStore.Append(new AuditEntry
        {
            UserId = Environment.UserName,
            RunId = req.RunId,
            EntryType = "run_tie_out",
            TargetJson = JsonSerializer.Serialize(new { ledger_path = ledger.FilePath, bank_path = bank.FilePath }),
            NewValue = result.Unexplained.ToString(CultureInfo.InvariantCulture),
            Status = $"ties={result.ArithmeticTiesOut};above_materiality={result.UnexplainedAboveMateriality};wp={result.WpStatus}",
            Reasoning = JsonSerializer.Serialize(Payload(result)),
        });

        var payload = Payload(result);
        await hub.Clients.All.SendAsync(SessionHubEvents.TieoutCompleted, new { runId = req.RunId, result = payload });
        return Ok(payload);
    }

    static object Payload(TieOutResult r) => new
    {
        arithmetic_ties_out = r.ArithmeticTiesOut,
        ledger_total = r.LedgerTotal.ToString(CultureInfo.InvariantCulture),
        bank_total = r.BankTotal.ToString(CultureInfo.InvariantCulture),
        explained = r.Explained.ToString(CultureInfo.InvariantCulture),
        unexplained = r.Unexplained.ToString(CultureInfo.InvariantCulture),
        wp_status = r.WpStatus,
        wp_total = r.WpTotal?.ToString(CultureInfo.InvariantCulture),
        unexplained_above_materiality = r.UnexplainedAboveMateriality,
        materiality_status = r.MaterialityStatus,
    };

    static object Error(string code, string message) => new { error = new { code, message } };
}

public sealed class TieOutRequest
{
    public string RunId { get; set; } = "";
    public string? LedgerFileId { get; set; }
    public string? BankFileId { get; set; }
    public string? WpTotal { get; set; }
}
