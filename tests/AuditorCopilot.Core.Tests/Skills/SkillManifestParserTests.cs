using AuditorCopilot.Core.Skills;

namespace AuditorCopilot.Core.Tests.Skills;

public sealed class SkillManifestParserTests
{
    const string Valid = """
        ---
        name: Lease Workpaper (CompanyX standard)
        description: Build a lease working paper per CompanyX policy.
        knowledge_tier: global
        ---
        # Steps
        1. Classify the lease under IFRS 16.
        2. Cite the source clause for every figure.
        """;

    [Fact]
    public void Valid_ParsesNameDescriptionInstructionsHashAndTier()
    {
        var r = SkillManifestParser.Parse(Valid, SkillScope.Global, "lease-workpaper", "/skills/lease-workpaper");
        Assert.True(r.Ok);
        var s = r.Skill!;
        Assert.Equal("global:lease-workpaper", s.Id);
        Assert.Equal("Lease Workpaper (CompanyX standard)", s.Name);
        Assert.StartsWith("Build a lease working paper", s.Description);
        Assert.Equal("global", s.KnowledgeTier);
        // Instructions = body after the closing fence (no frontmatter leakage).
        Assert.Contains("Classify the lease under IFRS 16", s.InstructionsText);
        Assert.DoesNotContain("description:", s.InstructionsText);
        Assert.Equal(64, s.InstructionsHash.Length);
    }

    [Fact]
    public void KnowledgeTier_IsOptional()
    {
        const string noTier = "---\nname: X\ndescription: Y\n---\nBody here.";
        var r = SkillManifestParser.Parse(noTier, SkillScope.Engagement, "x", "/x");
        Assert.True(r.Ok);
        Assert.Null(r.Skill!.KnowledgeTier);
        Assert.Equal("engagement:x", r.Skill!.Id);
    }

    [Theory]
    [InlineData("# no frontmatter\nbody")]                       // no fences at all
    [InlineData("---\ndescription: only desc\n---\nbody")]       // missing name
    [InlineData("---\nname: only name\n---\nbody")]              // missing description
    [InlineData("---\nname:\ndescription:\n---\nbody")]          // empty values
    public void Malformed_IsRejectedWithReason(string raw)
    {
        var r = SkillManifestParser.Parse(raw, SkillScope.Global, "m", "/m");
        Assert.False(r.Ok);
        Assert.Null(r.Skill);
        Assert.False(string.IsNullOrWhiteSpace(r.RejectionReason));
    }

    [Fact]
    public void Hash_IsDeterministic_ForSameBody()
    {
        var a = SkillManifestParser.Parse(Valid, SkillScope.Global, "lease-workpaper", "/x").Skill!;
        var b = SkillManifestParser.Parse(Valid, SkillScope.Global, "lease-workpaper", "/y").Skill!;
        Assert.Equal(a.InstructionsHash, b.InstructionsHash);
    }
}
