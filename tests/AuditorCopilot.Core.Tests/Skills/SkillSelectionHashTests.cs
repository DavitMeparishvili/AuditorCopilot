using AuditorCopilot.Core.Skills;

namespace AuditorCopilot.Core.Tests.Skills;

public sealed class SkillSelectionHashTests
{
    static Skill Make(string id, string instructions) =>
        new(id, id, "desc", SkillScope.Global, instructions,
            "h", null, "/" + id, [], [], []);

    [Fact]
    public void EmptySelection_NullHashAndIds()
    {
        var sel = SkillSelection.Build([]);
        Assert.Null(sel.CombinedSkillHash);
        Assert.Null(sel.SkillIdsJson);
        Assert.Equal("(no skills enabled)", sel.InstructionsBlock);
    }

    [Fact]
    public void Hash_IsOrderIndependent_OfRequestOrder()
    {
        var a = Make("global:a", "alpha instructions");
        var b = Make("global:b", "beta instructions");
        var s1 = SkillSelection.Build([a, b]);
        var s2 = SkillSelection.Build([b, a]); // reversed request order
        Assert.Equal(s1.CombinedSkillHash, s2.CombinedSkillHash);
    }

    [Fact]
    public void DifferentInstructions_ProduceDifferentHashes()
    {
        var s1 = SkillSelection.Build([Make("global:a", "alpha")]);
        var s2 = SkillSelection.Build([Make("global:a", "ALPHA changed")]);
        Assert.NotEqual(s1.CombinedSkillHash, s2.CombinedSkillHash);
    }

    [Fact]
    public void EditingBody_ChangesHash()
    {
        var before = SkillSelection.Build([Make("global:a", "step 1; step 2")]);
        var after = SkillSelection.Build([Make("global:a", "step 1; step 2; step 3")]);
        Assert.NotEqual(before.CombinedSkillHash, after.CombinedSkillHash);
    }

    [Fact]
    public void InstructionsBlock_And_IdsJson_ContainEnabledSkills()
    {
        var sel = SkillSelection.Build([Make("global:a", "alpha"), Make("global:b", "beta")]);
        Assert.Contains("alpha", sel.InstructionsBlock);
        Assert.Contains("beta", sel.InstructionsBlock);
        Assert.Contains("global:a", sel.SkillIdsJson!);
        Assert.Contains("global:b", sel.SkillIdsJson!);
    }

    [Fact]
    public void Duplicate_Ids_AreCollapsed()
    {
        var sel = SkillSelection.Build([Make("global:a", "alpha"), Make("global:a", "alpha")]);
        Assert.Single(sel.Skills);
    }
}
