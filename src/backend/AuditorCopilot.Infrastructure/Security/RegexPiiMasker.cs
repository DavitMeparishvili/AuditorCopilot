using System.Text.RegularExpressions;
using AuditorCopilot.Core.Security;
using Microsoft.Extensions.Options;

namespace AuditorCopilot.Infrastructure.Security;

/// <summary>
/// Best-effort regex PII masker (D68, §4.5). Replaces matches with typed placeholders — <c>[SSN]</c>,
/// <c>[EMAIL]</c>, <c>[PHONE]</c>, <c>[IBAN]</c> — for the patterns enabled in <c>Security:PiiMasking</c>.
/// Honest framing: this REDUCES exposure of obvious PII; it is not a guarantee (ADR-005). Applied only
/// at the <c>search_documents</c> egress seam on document-derived text — never numeric SQL results.
/// </summary>
public sealed partial class RegexPiiMasker : IPiiMasker
{
    readonly bool _ssn, _email, _phone, _iban;

    public RegexPiiMasker(IOptions<PiiMaskingOptions> options)
    {
        var o = options.Value;
        var set = new HashSet<string>(o.Patterns ?? [], StringComparer.OrdinalIgnoreCase);
        _ssn = set.Contains("ssn");
        _email = set.Contains("email");
        _phone = set.Contains("phone");
        _iban = set.Contains("iban");
    }

    // Order matters: IBAN and email before phone (phone's digit run could otherwise nibble an IBAN/SSN).
    [GeneratedRegex(@"\b[A-Z]{2}\d{2}[A-Z0-9]{10,30}\b")]
    private static partial Regex IbanRegex();

    [GeneratedRegex(@"\b[A-Za-z0-9._%+\-]+@[A-Za-z0-9.\-]+\.[A-Za-z]{2,}\b")]
    private static partial Regex EmailRegex();

    [GeneratedRegex(@"\b\d{3}-\d{2}-\d{4}\b")]
    private static partial Regex SsnRegex();

    // Phone: optional +country, then a 7+ digit grouping with spaces/dashes/parens. Anchored to avoid
    // swallowing plain decimals like 4,750.00 (no parens/dashes/leading +, fewer than 7 digits grouped).
    [GeneratedRegex(@"(?<!\d)(\+\d{1,3}[\s\-]?)?\(?\d{3}\)?[\s\-]\d{3}[\s\-]\d{4}(?!\d)")]
    private static partial Regex PhoneRegex();

    public string Mask(string text)
    {
        if (string.IsNullOrEmpty(text)) return text;
        var s = text;
        if (_iban) s = IbanRegex().Replace(s, "[IBAN]");
        if (_email) s = EmailRegex().Replace(s, "[EMAIL]");
        if (_ssn) s = SsnRegex().Replace(s, "[SSN]");
        if (_phone) s = PhoneRegex().Replace(s, "[PHONE]");
        return s;
    }
}
