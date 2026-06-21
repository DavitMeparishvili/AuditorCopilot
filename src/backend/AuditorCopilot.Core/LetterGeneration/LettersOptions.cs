using System.ComponentModel.DataAnnotations;

namespace AuditorCopilot.Core.LetterGeneration;

/// <summary>Configuration for Phase 3 confirmation-letter generation (§4.9, D34).</summary>
public sealed class LettersOptions
{
    /// <summary>
    /// Root-relative output folder for generated .docx files.
    /// Defaults to "{EngagementRoot}/letters/output".
    /// Must be inside the engagement root — validated on startup.
    /// </summary>
    public string? OutputFolder { get; set; }

    /// <summary>Maximum accounts per generate_confirmation_letters call. Must be 1–1000.</summary>
    [Range(1, 1000)]
    public int MaxAccountsPerRun { get; set; } = 200;

    /// <summary>
    /// Engagement audit-firm name used to populate the <c>AuditFirmName</c> merge field —
    /// this value is not present in the aging file, so it is injected into the system prompt.
    /// If null, the agent is instructed to ask the user before generating.
    /// </summary>
    public string? AuditFirmName { get; set; }

    /// <summary>
    /// Number of days after the letter date by which confirmations are requested; used to
    /// compute the <c>ConfirmationDeadline</c> merge field (also absent from the aging file).
    /// </summary>
    [Range(0, 365)]
    public int ConfirmationDeadlineDays { get; set; } = 14;

    /// <summary>
    /// Period-end date that balances are confirmed as of (the <c>BalanceAsOfDate</c> merge field).
    /// An engagement-level fact, not present in the aging file. If null, the agent is instructed to
    /// ask the user before generating.
    /// </summary>
    public string? BalanceAsOfDate { get; set; }

    /// <summary>
    /// Reply-to address printed on each letter for returned confirmations (the
    /// <c>ConfirmationReplyEmail</c> merge field). The firm's address, not the customer's — so it is
    /// not in the aging file. If null, the agent is instructed to ask the user before generating.
    /// </summary>
    public string? ConfirmationReplyEmail { get; set; }
}
