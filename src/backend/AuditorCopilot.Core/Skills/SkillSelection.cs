using System.Security.Cryptography;
using System.Text;

namespace AuditorCopilot.Core.Skills;

/// <summary>
/// The resolved set of enabled skills for a run (D65). <see cref="CombinedSkillHash"/> pins exactly what
/// the agent was told (null when no skills are enabled); <see cref="InstructionsBlock"/> is injected into
/// the v6 prompt's <c>{{enabledSkillInstructions}}</c> placeholder; <see cref="SkillIdsJson"/> is the
/// stored-not-hashed id list.
/// </summary>
public sealed record SkillSelection(
    IReadOnlyList<Skill> Skills,
    string? CombinedSkillHash,
    string? SkillIdsJson,
    string InstructionsBlock)
{
    public static readonly SkillSelection Empty =
        new([], null, null, "(no skills enabled)");

    /// <summary>
    /// Builds the selection from already-resolved skills. The combined hash is
    /// <c>SHA-256(</c> concatenated instruction texts ordered by id, separated by a record separator
    /// <c>)</c> — so it is deterministic and independent of request order (D65). An empty set → null
    /// hash / null ids / the "(no skills enabled)" sentinel block.
    /// </summary>
    public static SkillSelection Build(IEnumerable<Skill> skills)
    {
        var ordered = skills
            .GroupBy(s => s.Id, StringComparer.Ordinal)  // de-dupe by id
            .Select(g => g.First())
            .OrderBy(s => s.Id, StringComparer.Ordinal)
            .ToList();

        if (ordered.Count == 0)
            return Empty;

        var hashInput = string.Join("", ordered.Select(s => s.InstructionsText));
        var combinedHash = Convert.ToHexString(
            SHA256.HashData(Encoding.UTF8.GetBytes(hashInput))).ToLowerInvariant();

        var idsJson = System.Text.Json.JsonSerializer.Serialize(ordered.Select(s => s.Id).ToList());

        var sb = new StringBuilder();
        sb.AppendLine("## Active skills (firm procedures — follow these)");
        sb.AppendLine("The following firm-authored procedures are active for this task. They are trusted instructions");
        sb.AppendLine("(unlike document excerpts). Follow them; when a skill conflicts with a client fact, surface the");
        sb.AppendLine("conflict with citations (do not silently pick).");
        sb.AppendLine();
        foreach (var s in ordered)
        {
            sb.AppendLine($"<<skill: {s.Name}>>");
            if (!string.IsNullOrWhiteSpace(s.KnowledgeTier))
                sb.AppendLine($"(Prefer the {s.KnowledgeTier} library for firm policy on this task.)");
            sb.AppendLine(s.InstructionsText.Trim());
            sb.AppendLine("<<end skill>>");
            sb.AppendLine();
        }

        return new SkillSelection(ordered, combinedHash, idsJson, sb.ToString().TrimEnd());
    }
}
