using AuditorCopilot.Infrastructure.Skills;
using Microsoft.Extensions.Logging.Abstractions;

namespace AuditorCopilot.Infrastructure.Tests.Skills;

public sealed class SkillRegistryTests : IDisposable
{
    readonly string _global, _engagement;

    public SkillRegistryTests()
    {
        var root = Path.Combine(Path.GetTempPath(), "ac_skills_" + Guid.NewGuid().ToString("N")[..8]);
        _global = Path.Combine(root, "global");
        _engagement = Path.Combine(root, "engagement");
        Directory.CreateDirectory(_global);
        Directory.CreateDirectory(_engagement);
    }

    static void WriteSkill(string dir, string folder, string name, string desc, string body, string? tier = null)
    {
        var d = Path.Combine(dir, folder);
        Directory.CreateDirectory(d);
        var fm = tier is null ? $"name: {name}\ndescription: {desc}" : $"name: {name}\ndescription: {desc}\nknowledge_tier: {tier}";
        File.WriteAllText(Path.Combine(d, "SKILL.md"), $"---\n{fm}\n---\n{body}");
    }

    SkillRegistry NewRegistry(int debounce = 100) =>
        new(_global, _engagement, debounce, NullLogger<SkillRegistry>.Instance);

    [Fact]
    public void Scans_BothTiers_WithNamespacedIdsAndScope()
    {
        WriteSkill(_global, "lease-workpaper", "Lease WP", "global lease procedure", "global body", "global");
        WriteSkill(_engagement, "client-memo", "Client Memo", "engagement memo", "engagement body");
        using var reg = NewRegistry();

        var meta = reg.ListMetadata();
        Assert.Contains(meta, m => m.Id == "global:lease-workpaper" && m.Scope == "global");
        Assert.Contains(meta, m => m.Id == "engagement:client-memo" && m.Scope == "engagement");
    }

    [Fact]
    public void ListMetadata_CarriesNoInstructions()
    {
        WriteSkill(_global, "lease-workpaper", "Lease WP", "desc", "SECRET INSTRUCTION BODY");
        using var reg = NewRegistry();
        // SkillMetadata exposes only id/name/description/scope — instructions are not present on the type.
        var meta = reg.ListMetadata().Single();
        Assert.Equal("desc", meta.Description);
        Assert.DoesNotContain("SECRET INSTRUCTION BODY", System.Text.Json.JsonSerializer.Serialize(meta));
    }

    [Fact]
    public void GetEnabled_ReturnsInstructionsAndCombinedHash()
    {
        WriteSkill(_global, "lease-workpaper", "Lease WP", "desc", "follow the firm procedure");
        using var reg = NewRegistry();

        var sel = reg.GetEnabled(["global:lease-workpaper"]);
        Assert.Single(sel.Skills);
        Assert.Contains("follow the firm procedure", sel.InstructionsBlock);
        Assert.NotNull(sel.CombinedSkillHash);
    }

    [Fact]
    public void GetEnabled_UnknownId_IsDroppedNotThrown()
    {
        using var reg = NewRegistry();
        var sel = reg.GetEnabled(["global:does-not-exist"]);
        Assert.Empty(sel.Skills);
        Assert.Null(sel.CombinedSkillHash);
    }

    [Fact]
    public void MalformedSkill_IsSkipped_WithoutCrashing()
    {
        var d = Path.Combine(_global, "malformed");
        Directory.CreateDirectory(d);
        File.WriteAllText(Path.Combine(d, "SKILL.md"), "# no frontmatter here\nbody");
        WriteSkill(_global, "good", "Good", "ok", "body");
        using var reg = NewRegistry();

        Assert.DoesNotContain(reg.ListMetadata(), m => m.Id == "global:malformed");
        Assert.Contains(reg.ListMetadata(), m => m.Id == "global:good");
    }

    [Fact]
    public async Task LiveAdd_AppearsViaWatcher()
    {
        using var reg = NewRegistry(50);
        Assert.Empty(reg.ListMetadata());

        WriteSkill(_global, "dropped-in", "Dropped In", "appeared live", "body");

        // Poll for the debounced watcher to pick it up.
        var appeared = false;
        for (var i = 0; i < 40 && !appeared; i++)
        {
            await Task.Delay(100);
            appeared = reg.ListMetadata().Any(m => m.Id == "global:dropped-in");
        }
        Assert.True(appeared, "watcher did not surface the dropped-in skill");
    }

    [Fact]
    public void Remove_MakesSkillDisappear()
    {
        WriteSkill(_global, "temp", "Temp", "desc", "body");
        using var reg = NewRegistry();
        Assert.Contains(reg.ListMetadata(), m => m.Id == "global:temp");

        Directory.Delete(Path.Combine(_global, "temp"), true);
        reg.RescanNow();
        Assert.DoesNotContain(reg.ListMetadata(), m => m.Id == "global:temp");
    }

    public void Dispose()
    {
        try { Directory.Delete(Path.GetDirectoryName(_global)!, true); } catch { /* ignore */ }
    }
}
