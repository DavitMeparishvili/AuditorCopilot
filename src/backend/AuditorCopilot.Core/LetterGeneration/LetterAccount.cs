namespace AuditorCopilot.Core.LetterGeneration;

/// <summary>One account entry in a generate_confirmation_letters call.</summary>
public sealed class LetterAccount
{
    /// <summary>Key = PascalCase placeholder name from the template; value = replacement text.</summary>
    public required IReadOnlyDictionary<string, string> MergeFields { get; init; }
}
