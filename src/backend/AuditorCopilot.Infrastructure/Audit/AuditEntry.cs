namespace AuditorCopilot.Infrastructure.Audit;

public sealed class AuditEntry
{
    public long Seq { get; set; }
    public string TsUtc { get; set; } = "";
    public string UserId { get; set; } = "";
    public string RunId { get; set; } = "";
    public string EntryType { get; set; } = ""; // run_started | proposal_emitted | decision | run_terminal
    public string? ProposalId { get; set; }
    public string? Action { get; set; }
    public string? TargetJson { get; set; }
    public string? OldValue { get; set; }
    public string? NewValue { get; set; }
    public string? Reasoning { get; set; }
    public string? CitationsJson { get; set; }
    public string? SqlExecuted { get; set; }
    public string? ModelUsed { get; set; }
    public string? SystemPromptHash { get; set; }
    public string? ToolCallsJson { get; set; }
    public string? Status { get; set; }
    public int? PromptTokens { get; set; }
    public int? CompletionTokens { get; set; }
    public string? EstCostUsd { get; set; }

    // Phase 5 (D65/D66, §4.4). All nullable. skill_hash + run_mode are appended to the hashed
    // payload ONLY when non-null (so pre-Phase-5 rows hash identically); skill_ids is stored but
    // not hashed (it is implied by skill_hash).
    public string? SkillIds { get; set; }   // JSON array of enabled skill ids
    public string? SkillHash { get; set; }  // combined SHA-256 of enabled-skill instruction texts
    public string? RunMode { get; set; }    // 'agent' | 'chat'

    public string PrevHash { get; set; } = "";
    public string Hash { get; set; } = "";
}
