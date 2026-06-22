using AuditorCopilot.Core.LetterGeneration;

namespace AuditorCopilot.Core.Tests.LetterGeneration;

public sealed class MergeFieldResolverTests
{
    static readonly DateOnly TestDate = new(2026, 6, 21);

    readonly MergeFieldResolver _resolver = new();

    static ResolveContext Ctx(
        IReadOnlyDictionary<string, string>? cfg = null,
        IReadOnlyDictionary<string, string>? ask = null) =>
        new(TestDate,
            cfg ?? new Dictionary<string, string>(),
            ask ?? new Dictionary<string, string>());

    static IReadOnlyList<IReadOnlyDictionary<string, string>> OneRow(params (string k, string v)[] cols)
    {
        var row = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var (k, v) in cols) row[k] = v;
        return [row];
    }

    // ── Column binding ────────────────────────────────────────────────────────────

    [Fact]
    public void Column_RawFormat_PassesThroughValue()
    {
        var set = new TemplateBindingSet([new("AccountName", BindingSource.Column, Ref: "account_name")]);
        var result = _resolver.Resolve(set, OneRow(("account_name", "Acme Corp")), Ctx());

        Assert.Empty(result.Errors);
        Assert.Single(result.Letters);
        Assert.Equal("Acme Corp", result.Letters[0]["AccountName"]);
    }

    [Fact]
    public void Column_CurrencyFormat_FormatsAsDollar()
    {
        var set = new TemplateBindingSet([new("Balance", BindingSource.Column, Ref: "balance", Format: "currency")]);
        var result = _resolver.Resolve(set, OneRow(("balance", "25000")), Ctx());

        Assert.Empty(result.Errors);
        Assert.Equal("$25,000.00", result.Letters[0]["Balance"]);
    }

    [Fact]
    public void Column_DateFormat_FormatsHumanReadable()
    {
        var set = new TemplateBindingSet([new("StartDate", BindingSource.Column, Ref: "start_date", Format: "date")]);
        var result = _resolver.Resolve(set, OneRow(("start_date", "2025-12-31")), Ctx());

        Assert.Empty(result.Errors);
        Assert.Equal("December 31, 2025", result.Letters[0]["StartDate"]);
    }

    [Fact]
    public void Column_MissingColumn_ReturnsError()
    {
        var set = new TemplateBindingSet([new("AccountName", BindingSource.Column, Ref: "account_name")]);
        var result = _resolver.Resolve(set, OneRow(("wrong_col", "x")), Ctx());

        Assert.NotEmpty(result.Errors);
        Assert.Contains(result.Errors, e => e.Contains("account_name"));
        Assert.Empty(result.Letters); // errors in column mapping → no valid letters
    }

    [Fact]
    public void Column_MultipleRows_ProducesOneMergeMapPerRow()
    {
        var set = new TemplateBindingSet([new("Name", BindingSource.Column, Ref: "name")]);
        var rows = new List<IReadOnlyDictionary<string, string>>
        {
            new Dictionary<string, string> { ["name"] = "Alice" },
            new Dictionary<string, string> { ["name"] = "Bob" },
        };
        var result = _resolver.Resolve(set, rows, Ctx());

        Assert.Empty(result.Errors);
        Assert.Equal(2, result.Letters.Count);
        Assert.Equal("Alice", result.Letters[0]["Name"]);
        Assert.Equal("Bob",   result.Letters[1]["Name"]);
    }

    // ── Const binding ─────────────────────────────────────────────────────────────

    [Fact]
    public void Const_InlineValue_UsesValue()
    {
        var set = new TemplateBindingSet([new("AuditFirm", BindingSource.Const, Value: "Mills & Reeve LLP")]);
        var result = _resolver.Resolve(set, OneRow(("x", "y")), Ctx());

        Assert.Empty(result.Errors);
        Assert.Equal("Mills & Reeve LLP", result.Letters[0]["AuditFirm"]);
    }

    [Fact]
    public void Const_ConfigRef_UsesConfigValue()
    {
        var cfg = new Dictionary<string, string> { ["Letters:AuditFirmName"] = "KPMG LLP" };
        var set = new TemplateBindingSet([
            new("AuditFirm", BindingSource.Const, Ref: "Letters:AuditFirmName")]);
        var result = _resolver.Resolve(set, OneRow(("x", "y")), Ctx(cfg: cfg));

        Assert.Empty(result.Errors);
        Assert.Equal("KPMG LLP", result.Letters[0]["AuditFirm"]);
    }

    [Fact]
    public void Const_NeitherValueNorConfig_ReturnsError()
    {
        var set = new TemplateBindingSet([
            new("AuditFirm", BindingSource.Const, Ref: "Letters:AuditFirmName")]);
        var result = _resolver.Resolve(set, OneRow(("x", "y")), Ctx());

        Assert.NotEmpty(result.Errors);
        Assert.Contains(result.Errors, e => e.Contains("AuditFirm"));
    }

    // ── Today binding ─────────────────────────────────────────────────────────────

    [Fact]
    public void Today_NoOffset_FormatsTestDate()
    {
        var set = new TemplateBindingSet([new("LetterDate", BindingSource.Today)]);
        var result = _resolver.Resolve(set, OneRow(("x", "y")), Ctx());

        Assert.Empty(result.Errors);
        Assert.Equal("June 21, 2026", result.Letters[0]["LetterDate"]);
    }

    [Fact]
    public void Today_PositiveOffset_AddsOffset()
    {
        var set = new TemplateBindingSet([new("Deadline", BindingSource.Today, OffsetDays: 14)]);
        var result = _resolver.Resolve(set, OneRow(("x", "y")), Ctx());

        Assert.Empty(result.Errors);
        Assert.Equal("July 5, 2026", result.Letters[0]["Deadline"]);
    }

    [Fact]
    public void Today_RawFormat_ProducesIsoDate()
    {
        var set = new TemplateBindingSet([new("AsOf", BindingSource.Today, Format: "raw")]);
        var result = _resolver.Resolve(set, OneRow(("x", "y")), Ctx());

        Assert.Empty(result.Errors);
        Assert.Equal("2026-06-21", result.Letters[0]["AsOf"]);
    }

    // ── Ask binding ───────────────────────────────────────────────────────────────

    [Fact]
    public void Ask_AnswerProvided_UsesAnswer()
    {
        var ask = new Dictionary<string, string> { ["ReplyEmail"] = "audit@firm.com" };
        var set = new TemplateBindingSet([new("ReplyEmail", BindingSource.Ask)]);
        var result = _resolver.Resolve(set, OneRow(("x", "y")), Ctx(ask: ask));

        Assert.Empty(result.Errors);
        Assert.Empty(result.UnresolvedAsks);
        Assert.Equal("audit@firm.com", result.Letters[0]["ReplyEmail"]);
    }

    [Fact]
    public void Ask_NoAnswer_AddedToUnresolvedAsks_NotError()
    {
        var set = new TemplateBindingSet([new("ReplyEmail", BindingSource.Ask)]);
        var result = _resolver.Resolve(set, OneRow(("x", "y")), Ctx());

        Assert.Empty(result.Errors);
        Assert.Contains("ReplyEmail", result.UnresolvedAsks);
        Assert.Empty(result.Letters); // no letters returned when asks pending
    }

    [Fact]
    public void Ask_MultipleUnresolved_AllInList()
    {
        var set = new TemplateBindingSet([
            new("Email",  BindingSource.Ask),
            new("Phone",  BindingSource.Ask),
        ]);
        var result = _resolver.Resolve(set, OneRow(("x", "y")), Ctx());

        Assert.Empty(result.Errors);
        Assert.Equal(2, result.UnresolvedAsks.Count);
    }

    // ── Unbound → hard error ──────────────────────────────────────────────────────

    [Fact]
    public void Unbound_ReturnsError()
    {
        var set = new TemplateBindingSet([new("SomeField", BindingSource.Unbound)]);
        var result = _resolver.Resolve(set, OneRow(("x", "y")), Ctx());

        Assert.NotEmpty(result.Errors);
        Assert.Contains(result.Errors, e => e.Contains("SomeField") && e.Contains("unbound"));
    }

    // ── Determinism ───────────────────────────────────────────────────────────────

    [Fact]
    public void Resolve_SameInputs_IdenticalOutput()
    {
        var set = new TemplateBindingSet([
            new("Name",    BindingSource.Column, Ref: "name"),
            new("Firm",    BindingSource.Const,  Value: "Acme Audit"),
            new("Date",    BindingSource.Today,  OffsetDays: 0),
        ]);
        var rows = new List<IReadOnlyDictionary<string, string>>
        {
            new Dictionary<string, string> { ["name"] = "Alice" },
            new Dictionary<string, string> { ["name"] = "Bob" },
        };
        var ctx = Ctx();

        var r1 = _resolver.Resolve(set, rows, ctx);
        var r2 = _resolver.Resolve(set, rows, ctx);

        Assert.Equal(r1.Letters.Count, r2.Letters.Count);
        for (var i = 0; i < r1.Letters.Count; i++)
        {
            foreach (var kv in r1.Letters[i])
                Assert.Equal(kv.Value, r2.Letters[i][kv.Key]);
        }
    }

    // ── Mixed bindings ────────────────────────────────────────────────────────────

    [Fact]
    public void MixedBindings_HappyPath_ProducesCompleteLetters()
    {
        var cfg = new Dictionary<string, string> { ["Letters:BalanceAsOfDate"] = "December 31, 2025" };
        var ask = new Dictionary<string, string> { ["ReplyEmail"] = "confirm@firm.com" };

        var set = new TemplateBindingSet([
            new("AccountName",  BindingSource.Column, Ref: "account_name"),
            new("Balance",      BindingSource.Column, Ref: "balance", Format: "currency"),
            new("AuditFirm",    BindingSource.Const,  Value: "Test Firm LLP"),
            new("AsOfDate",     BindingSource.Const,  Ref: "Letters:BalanceAsOfDate"),
            new("LetterDate",   BindingSource.Today),
            new("Deadline",     BindingSource.Today,  OffsetDays: 14),
            new("ReplyEmail",   BindingSource.Ask),
        ]);

        var rows = new[]
        {
            new Dictionary<string, string> { ["account_name"] = "Acme Corp", ["balance"] = "25000" }
                as IReadOnlyDictionary<string, string>,
        };

        var result = _resolver.Resolve(set, rows, Ctx(cfg: cfg, ask: ask));

        Assert.Empty(result.Errors);
        Assert.Empty(result.UnresolvedAsks);
        Assert.Single(result.Letters);

        var letter = result.Letters[0];
        Assert.Equal("Acme Corp",         letter["AccountName"]);
        Assert.Equal("$25,000.00",        letter["Balance"]);
        Assert.Equal("Test Firm LLP",     letter["AuditFirm"]);
        Assert.Equal("December 31, 2025", letter["AsOfDate"]);
        Assert.Equal("June 21, 2026",     letter["LetterDate"]);
        Assert.Equal("July 5, 2026",      letter["Deadline"]);
        Assert.Equal("confirm@firm.com",  letter["ReplyEmail"]);
    }
}
