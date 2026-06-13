namespace AuditorCopilot.Infrastructure.DuckDb;

public sealed class DuckOptions
{
    public int StatementTimeoutSeconds { get; set; } = 30;
    public string MemoryLimit { get; set; } = "2GB";
    public int RowCap { get; set; } = 100_000;
}
