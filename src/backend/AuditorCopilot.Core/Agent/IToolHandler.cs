using AuditorCopilot.Core.Models;

namespace AuditorCopilot.Core.Agent;

public interface IToolHandler
{
    string ToolName { get; }
    ToolDefinition Definition { get; }
    Task<string> ExecuteAsync(string argumentsJson, CancellationToken ct);
}
