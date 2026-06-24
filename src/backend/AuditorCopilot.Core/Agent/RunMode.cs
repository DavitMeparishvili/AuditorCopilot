namespace AuditorCopilot.Core.Agent;

/// <summary>
/// Per-request run mode (D62, §6.3). <see cref="Agent"/> (default) = full tool set + autonomous plan +
/// proposals. <see cref="Chat"/> = read/analysis tools only; the write/terminal-write tools
/// (<c>emit_proposals</c>, <c>generate_confirmation_letters</c>) are withheld <b>structurally</b> from
/// the tool set, so chat can never write a cell or generate a document.
/// </summary>
public enum RunMode
{
    Agent,
    Chat,
}

public static class RunModeExtensions
{
    /// <summary>Parses the wire value ("agent" | "chat"); anything else (incl. null) → Agent (D62 default).</summary>
    public static RunMode ParseRunMode(string? value) =>
        string.Equals(value, "chat", StringComparison.OrdinalIgnoreCase) ? RunMode.Chat : RunMode.Agent;

    /// <summary>The lowercase wire/audit value recorded in <c>run_mode</c>.</summary>
    public static string ToWire(this RunMode mode) => mode == RunMode.Chat ? "chat" : "agent";
}
