namespace AuditorCopilot.Infrastructure.Skills;

/// <summary>Skills config (§4.12, D63).</summary>
public sealed class SkillsOptions
{
    /// <summary>Firm-global skills root; absent → only the per-engagement <c>skills/</c> dir is scanned.</summary>
    public string? GlobalDir { get; set; }

    /// <summary>FileSystemWatcher debounce in ms (D63).</summary>
    public int WatchDebounceMs { get; set; } = 500;
}
