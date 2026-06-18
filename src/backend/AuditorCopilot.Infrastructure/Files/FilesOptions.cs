namespace AuditorCopilot.Infrastructure.Files;

/// <summary>Phase 2 source-file registry configuration (§4.11). Bound from "Files".</summary>
public sealed class FilesOptions
{
    /// <summary>Guard against over-registration. Must be &gt; 0.</summary>
    public int MaxRegisteredFiles { get; set; } = 50;
}
