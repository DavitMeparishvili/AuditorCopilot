using AuditorCopilot.Core.Security;
using AuditorCopilot.Infrastructure.Security;
using Microsoft.Extensions.Options;

namespace AuditorCopilot.Core.Tests.Security;

public sealed class RegexPiiMaskerTests
{
    static RegexPiiMasker Masker(params string[] patterns) =>
        new(Options.Create(new PiiMaskingOptions
        {
            Enabled = true,
            Patterns = patterns.Length > 0 ? patterns.ToList() : new() { "ssn", "email", "phone", "iban" },
        }));

    [Fact]
    public void MasksEachTypeWithTypedPlaceholder()
    {
        var m = Masker();
        var input = "SSN 123-45-6789, email jane.doe@example.com, phone +1 (415) 555-0123, IBAN GB82WEST12345698765432.";
        var masked = m.Mask(input);
        Assert.Contains("[SSN]", masked);
        Assert.Contains("[EMAIL]", masked);
        Assert.Contains("[PHONE]", masked);
        Assert.Contains("[IBAN]", masked);
        Assert.DoesNotContain("123-45-6789", masked);
        Assert.DoesNotContain("jane.doe@example.com", masked);
        Assert.DoesNotContain("555-0123", masked);
        Assert.DoesNotContain("GB82WEST12345698765432", masked);
    }

    [Fact]
    public void NonPiiNumbers_AreUntouched()
    {
        var m = Masker();
        var input = "The amount 4,750.00 nets to 950.00; clause 4.2 caps the bonus at 12.5%.";
        var masked = m.Mask(input);
        Assert.Equal(input, masked);
    }

    [Fact]
    public void DisabledPatterns_PassThrough()
    {
        var m = Masker("email"); // only email enabled
        var input = "SSN 123-45-6789 and email jane.doe@example.com";
        var masked = m.Mask(input);
        Assert.Contains("123-45-6789", masked); // SSN not masked
        Assert.Contains("[EMAIL]", masked);
    }

    [Fact]
    public void Idempotent_MaskingMaskedText_IsNoOp()
    {
        var m = Masker();
        var once = m.Mask("SSN 123-45-6789, email jane.doe@example.com");
        var twice = m.Mask(once);
        Assert.Equal(once, twice);
    }
}
