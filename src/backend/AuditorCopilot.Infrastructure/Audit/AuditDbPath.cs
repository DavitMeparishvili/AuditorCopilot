namespace AuditorCopilot.Infrastructure.Audit;

/// <summary>
/// Single source of truth for resolving the audit DB file path and connection string.
/// Both <see cref="AuditStore"/> and the Phase 2 migration runner / source-file registry
/// point at the same SQLite file.
/// </summary>
public static class AuditDbPath
{
    public static string Resolve(string configuredPath)
    {
        var path = Environment.ExpandEnvironmentVariables(configuredPath);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        return path;
    }

    public static string ConnectionString(string configuredPath) =>
        $"Data Source={Resolve(configuredPath)};Pooling=False";
}
