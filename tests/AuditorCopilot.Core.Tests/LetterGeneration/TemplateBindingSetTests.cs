using AuditorCopilot.Core.LetterGeneration;

namespace AuditorCopilot.Core.Tests.LetterGeneration;

public sealed class TemplateBindingSetTests
{
    // ── Parse v2 object ────────────────────────────────────────────────────────────

    [Fact]
    public void ParseV2_FullBinding_RoundTrips()
    {
        const string json = """
            {
              "schemaVersion": 2,
              "fields": [
                {"name": "AccountName", "source": "column", "ref": "account_name"},
                {"name": "Balance",     "source": "column", "ref": "balance", "format": "currency"},
                {"name": "AuditFirm",   "source": "const",  "value": "Mills & Reeve LLP"},
                {"name": "Deadline",    "source": "today",   "offsetDays": 30},
                {"name": "ReplyEmail",  "source": "ask",     "askPrompt": "What reply-to email?"}
              ],
              "dataSource": {"fileId": "file-abc", "filter": "balance > :materiality"}
            }
            """;

        var set = TemplateBindingSet.Parse(json);

        Assert.Equal(5, set.Fields.Count);
        Assert.Equal(BindingSource.Column, set.Fields[0].Source);
        Assert.Equal("account_name", set.Fields[0].Ref);
        Assert.Equal("currency", set.Fields[1].Format);
        Assert.Equal(BindingSource.Const, set.Fields[2].Source);
        Assert.Equal("Mills & Reeve LLP", set.Fields[2].Value);
        Assert.Equal(BindingSource.Today, set.Fields[3].Source);
        Assert.Equal(30, set.Fields[3].OffsetDays);
        Assert.Equal(BindingSource.Ask, set.Fields[4].Source);
        Assert.Equal("What reply-to email?", set.Fields[4].AskPrompt);

        Assert.NotNull(set.DataSource);
        Assert.Equal("file-abc", set.DataSource!.FileId);
        Assert.Equal("balance > :materiality", set.DataSource.Filter);

        Assert.True(set.HasAnyBound);
        Assert.True(set.AllBound);
    }

    [Fact]
    public void ParseV2_UnknownSource_BecomesUnbound()
    {
        const string json = """
            {"schemaVersion":2,"fields":[{"name":"X","source":"magic"}]}
            """;
        var set = TemplateBindingSet.Parse(json);
        Assert.Equal(BindingSource.Unbound, set.Fields[0].Source);
        Assert.False(set.HasAnyBound);
        Assert.False(set.AllBound);
    }

    // ── Parse legacy array forms → all Unbound ────────────────────────────────────

    [Fact]
    public void ParseLegacyStringArray_AllUnbound()
    {
        var set = TemplateBindingSet.Parse("""["AccountName","Balance","ContactName"]""");
        Assert.Equal(3, set.Fields.Count);
        Assert.All(set.Fields, f => Assert.Equal(BindingSource.Unbound, f.Source));
        Assert.False(set.HasAnyBound);
    }

    [Fact]
    public void ParseLegacySchemaColumnArray_AllUnbound()
    {
        const string json = """
            [{"Name":"AccountName","DuckDbType":"placeholder"},
             {"Name":"Balance","DuckDbType":"placeholder"}]
            """;
        var set = TemplateBindingSet.Parse(json);
        Assert.Equal(2, set.Fields.Count);
        Assert.All(set.Fields, f => Assert.Equal(BindingSource.Unbound, f.Source));
    }

    [Fact]
    public void ParseLegacySchemaColumnCamelCase_AllUnbound()
    {
        const string json = """[{"name":"AccountName","duckDbType":"placeholder"}]""";
        var set = TemplateBindingSet.Parse(json);
        Assert.Equal(1, set.Fields.Count);
        Assert.Equal("AccountName", set.Fields[0].Name);
        Assert.Equal(BindingSource.Unbound, set.Fields[0].Source);
    }

    // ── Null / empty ──────────────────────────────────────────────────────────────

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void Parse_NullOrEmpty_ReturnsEmpty(string? input)
    {
        var set = TemplateBindingSet.Parse(input);
        Assert.Empty(set.Fields);
        Assert.False(set.HasAnyBound);
    }

    // ── Serialisation round-trip ──────────────────────────────────────────────────

    [Fact]
    public void Serialize_RoundTrip_PreservesAllFields()
    {
        var fields = new List<TemplateBinding>
        {
            new("AccountName", BindingSource.Column, Ref: "account_name"),
            new("Balance",     BindingSource.Column, Ref: "balance", Format: "currency"),
            new("AuditFirm",   BindingSource.Const,  Value: "Mills & Reeve LLP"),
            new("Deadline",    BindingSource.Today,   OffsetDays: 14),
            new("ReplyEmail",  BindingSource.Ask,     AskPrompt: "Email?"),
        };
        var ds = new DataSourceBinding("file-xyz", "balance > :materiality");
        var original = new TemplateBindingSet(fields, ds);

        var json = original.Serialize();
        var restored = TemplateBindingSet.Parse(json);

        Assert.Equal(5, restored.Fields.Count);
        Assert.Equal("account_name", restored.Fields[0].Ref);
        Assert.Equal("currency", restored.Fields[1].Format);
        Assert.Equal("Mills & Reeve LLP", restored.Fields[2].Value);
        Assert.Equal(14, restored.Fields[3].OffsetDays);
        Assert.Equal("Email?", restored.Fields[4].AskPrompt);
        Assert.Equal("file-xyz", restored.DataSource!.FileId);
        Assert.Equal("balance > :materiality", restored.DataSource.Filter);
    }

    [Fact]
    public void Serialize_ProducesSchemaVersion2()
    {
        var set = new TemplateBindingSet([new("X", BindingSource.Column, Ref: "x")]);
        var json = set.Serialize();
        Assert.Contains("\"schemaVersion\":2", json);
    }

    // ── Prompt summary ────────────────────────────────────────────────────────────

    [Fact]
    public void ToPromptSummary_ContainsBindingTags()
    {
        var set = new TemplateBindingSet([
            new("AccountName", BindingSource.Column, Ref: "account_name"),
            new("Balance",     BindingSource.Column, Ref: "balance", Format: "currency"),
            new("AuditFirm",   BindingSource.Const,  Value: "Mills"),
            new("Deadline",    BindingSource.Today,   OffsetDays: 30),
            new("ReplyEmail",  BindingSource.Ask),
        ]);

        var summary = set.ToPromptSummary();
        Assert.Contains("AccountName←col:account_name", summary);
        Assert.Contains("Balance←col:balance($)", summary);
        Assert.Contains("AuditFirm←const", summary);
        Assert.Contains("Deadline←today+30", summary);
        Assert.Contains("ReplyEmail←ASK", summary);
    }
}
