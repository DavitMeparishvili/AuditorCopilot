namespace AuditorCopilot.Core.Skills;

/// <summary>Where a skill is scanned from (D63). Used to namespace ids and badge the UI.</summary>
public enum SkillScope
{
    Global,
    Engagement,
}

public static class SkillScopeExtensions
{
    public static string ToWire(this SkillScope scope) => scope == SkillScope.Global ? "global" : "engagement";
}
