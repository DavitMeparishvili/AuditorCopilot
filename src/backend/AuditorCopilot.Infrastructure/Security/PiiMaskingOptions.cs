namespace AuditorCopilot.Infrastructure.Security;

/// <summary>PII masking config (§4.12, D68). Off by default. Bound from <c>Security:PiiMasking</c>.</summary>
public sealed class PiiMaskingOptions
{
    /// <summary>Master switch; default false (snippet-only, pre-egress when on).</summary>
    public bool Enabled { get; set; }

    /// <summary>Which detectors run when enabled. Values: ssn, email, phone, iban.</summary>
    public List<string> Patterns { get; set; } = new() { "ssn", "email", "phone", "iban" };
}
