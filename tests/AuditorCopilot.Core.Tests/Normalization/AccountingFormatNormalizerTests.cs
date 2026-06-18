using System.Globalization;
using AuditorCopilot.Core.Normalization;

namespace AuditorCopilot.Core.Tests.Normalization;

public sealed class AccountingFormatNormalizerTests
{
    readonly AccountingFormatNormalizer _n = new();
    static NormalizationOptions Opts(bool allowPercent = false) =>
        NormalizationOptions.Default with { AllowPercent = allowPercent };

    [Theory]
    [InlineData("$1,234.56", "1234.56")]
    [InlineData("1.234,56", "1234.56")]   // EU
    [InlineData("(1,234.56)", "-1234.56")]
    [InlineData("-1234.56", "-1234.56")]
    [InlineData("(500)", "-500")]
    [InlineData("1234", "1234")]
    [InlineData("$ 1,234.56 CR", "1234.56")]
    [InlineData("€1.000,00", "1000.00")]
    [InlineData("1,234,567.89", "1234567.89")]
    [InlineData("$-1,500.25", "-1500.25")]
    public void ParsesCommonFormats(string raw, string expected)
    {
        var r = _n.TryNormalize(raw, Opts());
        Assert.True(r.Succeeded, $"expected success for '{raw}', got {r.FailureReason}");
        Assert.Equal(decimal.Parse(expected, CultureInfo.InvariantCulture), r.Value);
    }

    [Theory]
    [InlineData("$")]          // currency only
    [InlineData("")]           // empty
    [InlineData("   ")]        // whitespace only
    [InlineData("abc")]        // unparseable
    public void FailsOnNonNumeric(string raw) =>
        Assert.False(_n.TryNormalize(raw, Opts()).Succeeded);

    [Theory]
    [InlineData("1,234")]      // single comma, 3 trailing digits → ambiguous
    [InlineData("1.234")]      // single dot, 3 trailing digits → ambiguous
    public void AmbiguousFormatFails(string raw)
    {
        var r = _n.TryNormalize(raw, Opts());
        Assert.False(r.Succeeded);
        Assert.Equal("ambiguous format", r.FailureReason);
    }

    [Fact]
    public void PercentParsesOnlyWhenAllowed()
    {
        Assert.False(_n.TryNormalize("12.5%", Opts(allowPercent: false)).Succeeded);
        var r = _n.TryNormalize("12.5%", Opts(allowPercent: true));
        Assert.True(r.Succeeded);
        Assert.Equal(12.5m, r.Value);
    }

    [Fact]
    public void FooterRowsDetected()
    {
        Assert.True(AccountingFormatNormalizer.IsFooterRow("Total", ["", ""]));
        Assert.True(AccountingFormatNormalizer.IsFooterRow("Grand Total", []));
        Assert.True(AccountingFormatNormalizer.IsFooterRow("Subtotal", []));
        // all other columns empty while amount present → footer
        Assert.True(AccountingFormatNormalizer.IsFooterRow("123.00", ["", null]));
        Assert.False(AccountingFormatNormalizer.IsFooterRow("123.00", ["REF001", "Acme"]));
    }

    [Fact]
    public void FailedSamplesCappedAtFive()
    {
        var raws = Enumerable.Range(0, 8).Select(i => $"bad{i}").ToList();
        var (_, report) = _n.NormalizeColumn("amount", raws!, Opts());
        Assert.Equal(8, report.FailedCount);
        Assert.Equal(5, report.FailedSamples.Count);
    }

    [Fact]
    public void GoldenMixedFormatsMatchesExpectedRowForRow()
    {
        var rawLines = File.ReadAllLines(TestFixtures.Golden("accounting_formats", "mixed_formats.csv")).Skip(1)
            .Where(l => l.Length > 0).ToList();
        var expLines = File.ReadAllLines(TestFixtures.Golden("accounting_formats", "expected_parsed.csv")).Skip(1)
            .Where(l => l.Length > 0).ToList();
        Assert.Equal(rawLines.Count, expLines.Count);

        var raws = rawLines.Select(l => (string?)TestFixtures.SplitFirstComma(l).Value).ToList();
        var (values, report) = _n.NormalizeColumn("amount", raws, Opts());

        for (var i = 0; i < expLines.Count; i++)
        {
            var (refId, expected) = TestFixtures.SplitFirstComma(expLines[i]);
            if (expected == "NULL")
                Assert.True(values[i] is null, $"{refId}: expected NULL, got {values[i]}");
            else
                Assert.Equal(decimal.Parse(expected, CultureInfo.InvariantCulture), values[i]);
        }

        // 30 rows: 23 parsed, 5 unparseable, 2 footer (Total/Subtotal).
        Assert.Equal(30, report.TotalRows);
        Assert.Equal(23, report.ParsedCount);
        Assert.Equal(5, report.FailedCount);
        Assert.Equal(2, report.ExcludedFooterCount);
    }
}
