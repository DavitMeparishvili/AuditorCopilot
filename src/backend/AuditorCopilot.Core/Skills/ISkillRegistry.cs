namespace AuditorCopilot.Core.Skills;

/// <summary>
/// Scans skill folders (global + per-engagement), live-reloads via a watcher, and serves the registry
/// (D63/D64, §4.3). <see cref="ListMetadata"/> exposes only id/name/description/scope (progressive
/// disclosure); <see cref="GetEnabled"/> returns the full skills + combined hash for prompt injection.
/// </summary>
public interface ISkillRegistry
{
    /// <summary>Metadata only (no instructions) for the UI / GET /api/skills.</summary>
    IReadOnlyList<SkillMetadata> ListMetadata();

    /// <summary>The full skill by id, or null if not present (e.g. deleted).</summary>
    Skill? Get(string id);

    /// <summary>
    /// Resolves the requested ids to a <see cref="SkillSelection"/> (full instructions + combined hash).
    /// Unknown ids are dropped (a deleted skill must not fail a run). Empty/no-match → <see cref="SkillSelection.Empty"/>.
    /// </summary>
    SkillSelection GetEnabled(IReadOnlyList<string>? ids);
}
