namespace AuditorCopilot.Infrastructure.Audit;

public sealed class AuditOptions
{
    public string DbPath { get; set; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "AuditorCopilot", "audit.db");
}
