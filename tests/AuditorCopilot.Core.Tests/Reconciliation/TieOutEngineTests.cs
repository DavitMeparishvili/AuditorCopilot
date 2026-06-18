using System.Globalization;
using System.Text.Json;
using AuditorCopilot.Core.Reconciliation;

namespace AuditorCopilot.Core.Tests.Reconciliation;

public sealed class TieOutEngineTests
{
    // Fake DuckDB query: returns the ledger total for ledger paths, bank total for bank paths.
    sealed class FakeQuery(decimal ledger, decimal bank) : ILedgerDecimalQuery
    {
        public Task<decimal> RunDecimalQueryAsync(string sql, CancellationToken ct) =>
            Task.FromResult(sql.Contains("ledger") ? ledger : bank);
    }

    static (decimal ledger, decimal bank, List<ApprovedProposalSummary> approved, decimal? wp, decimal? mat, JsonElement expect)
        LoadFixture(string name)
    {
        using var doc = JsonDocument.Parse(File.ReadAllText(TestFixtures.Golden("tieout", name)));
        var root = doc.RootElement.Clone();
        decimal D(string p) => decimal.Parse(root.GetProperty(p).GetString()!, CultureInfo.InvariantCulture);
        var approved = root.GetProperty("proposed_deltas").EnumerateArray()
            .Select(d => new ApprovedProposalSummary("0", d.GetString()!)).ToList();
        decimal? wp = root.GetProperty("wp_total").ValueKind == JsonValueKind.Null ? null
            : decimal.Parse(root.GetProperty("wp_total").GetString()!, CultureInfo.InvariantCulture);
        decimal? mat = root.GetProperty("materiality").ValueKind == JsonValueKind.Null ? null
            : decimal.Parse(root.GetProperty("materiality").GetString()!, CultureInfo.InvariantCulture);
        return (D("ledger"), D("bank"), approved, wp, mat, root.GetProperty("expect"));
    }

    async Task<TieOutResult> Run(string fixture)
    {
        var (ledger, bank, approved, wp, mat, _) = LoadFixture(fixture);
        var engine = new TieOutEngine(new FakeQuery(ledger, bank));
        var config = new TieOutConfig(0.01m, mat);
        return await engine.RunAsync("ledger.csv", "bank.csv", approved, wp, config);
    }

    [Fact]
    public async Task PassFixtureTies()
    {
        var r = await Run("tieout_pass.json");
        Assert.True(r.ArithmeticTiesOut);
        Assert.Equal(0m, r.Unexplained);
        Assert.False(r.UnexplainedAboveMateriality);
        Assert.Equal("verified", r.WpStatus);
        Assert.Equal("unconfigured", r.MaterialityStatus);
    }

    [Fact]
    public async Task ReconcilingDeltaTies()
    {
        var r = await Run("tieout_reconciling.json");
        Assert.True(r.ArithmeticTiesOut);
        Assert.Equal(500m, r.Explained);
        Assert.Equal(0m, r.Unexplained);
    }

    [Fact]
    public async Task FailFixtureFlagsAboveMateriality()
    {
        var r = await Run("tieout_fail.json");
        Assert.False(r.ArithmeticTiesOut);
        Assert.Equal(-100m, r.Unexplained);
        Assert.True(r.UnexplainedAboveMateriality);
        Assert.Equal("configured", r.MaterialityStatus);
        Assert.Equal("unverified", r.WpStatus);   // wp_total null (D25)
    }

    [Fact]
    public async Task BelowMaterialityVariantDoesNotFlag()
    {
        var (ledger, bank, approved, wp, _, _) = LoadFixture("tieout_fail.json");
        var engine = new TieOutEngine(new FakeQuery(ledger, bank));
        var r = await engine.RunAsync("ledger.csv", "bank.csv", approved, wp, new TieOutConfig(0.01m, 200m));
        Assert.False(r.UnexplainedAboveMateriality);   // |-100| <= 200
    }

    [Fact]
    public async Task WpMismatchReported()
    {
        var engine = new TieOutEngine(new FakeQuery(47250m, 47250m));
        var r = await engine.RunAsync("ledger.csv", "bank.csv", [], 99999m, new TieOutConfig(0.01m, null));
        Assert.Equal("mismatch", r.WpStatus);
    }

    [Fact]
    public async Task NullWpStillRunsArithmetic()
    {
        var engine = new TieOutEngine(new FakeQuery(100m, 100m));
        var r = await engine.RunAsync("ledger.csv", "bank.csv", [], null, new TieOutConfig(0.01m, null));
        Assert.Equal("unverified", r.WpStatus);
        Assert.True(r.ArithmeticTiesOut);
    }
}
