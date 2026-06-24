namespace AuditorCopilot.Core.Skills;

/// <summary>
/// A parsed markdown-instruction skill (D63, §6.8). <see cref="InstructionsText"/> is the markdown body
/// (the firm procedure); <see cref="InstructionsHash"/> pins it. Only id/name/description/scope are
/// exposed to the UI for routing (progressive disclosure, D64) — full instructions load only when the
/// skill is enabled.
/// </summary>
public sealed record Skill(
    string Id,                       // scope-namespaced, e.g. "global:lease-workpaper"
    string Name,
    string Description,
    SkillScope Scope,
    string InstructionsText,         // the markdown body after the closing frontmatter fence
    string InstructionsHash,         // SHA-256(InstructionsText), lowercase hex
    string? KnowledgeTier,           // "global" | "engagement" | null
    string FolderPath,
    IReadOnlyList<string> ReferencePaths,
    IReadOnlyList<string> TemplatePaths,
    IReadOnlyList<string> ScriptPaths);

/// <summary>Metadata-only view for the UI / GET /api/skills (no instructions — progressive disclosure).</summary>
public sealed record SkillMetadata(string Id, string Name, string Description, string Scope);
