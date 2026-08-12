namespace AuditorCopilot.Backend.Services;

/// <summary>
/// Phase 6 (§4.11). Persistence location for the small registered-engagements list (id/name/root).
/// v1 is a single JSON file under the app-data dir; Phase 7's installer treats it as <b>user data</b>
/// (preserved across updates, §10). Distinct from the singular <see cref="EngagementOptions"/> which
/// seeds the initial active root from existing config.
/// </summary>
public sealed class EngagementsOptions
{
    /// <summary>Absolute path to <c>engagements.json</c>. Empty → defaults to
    /// <c>%LOCALAPPDATA%/AuditorCopilot/engagements.json</c> (resolved at construction).</summary>
    public string RegistryPath { get; set; } = "";
}
