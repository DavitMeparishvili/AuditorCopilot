namespace AuditorCopilot.Core.Agent;

public sealed class AgentOptions
{
    public int MaxIterations { get; set; } = 15;
    public int RepeatThreshold { get; set; } = 3;
    public int RepromptCap { get; set; } = 2;
}
