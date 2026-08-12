using System.Security.Cryptography;
using System.Text.Json;

namespace AuditorCopilot.Backend.Services;

public sealed class SessionTokenService
{
    public string Token { get; } = GenerateToken();

    static string GenerateToken()
    {
        var bytes = new byte[32];
        RandomNumberGenerator.Fill(bytes);
        // URL-safe Base64: + → -, / → _, no padding — safe in query strings and headers
        return Convert.ToBase64String(bytes).Replace('+', '-').Replace('/', '_').TrimEnd('=');
    }

    public void WriteSessionFile(int port)
    {
        var configuredPath = Environment.GetEnvironmentVariable("AC_PORT_TOKEN_FILE");
        var path = string.IsNullOrWhiteSpace(configuredPath)
            ? Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "AuditorCopilot", "session.json")
            : Path.GetFullPath(Environment.ExpandEnvironmentVariables(configuredPath));
        var dir = Path.GetDirectoryName(path)
            ?? throw new InvalidOperationException("AC_PORT_TOKEN_FILE must include a directory");
        Directory.CreateDirectory(dir);
        var json = JsonSerializer.Serialize(new
        {
            port,
            token = Token,
            pid = Environment.ProcessId
        });
        File.WriteAllText(path, json);

        // Restrict to current user (Windows)
        if (OperatingSystem.IsWindows())
        {
            try
            {
                var info = new System.IO.FileInfo(path);
                var security = info.GetAccessControl();
                security.SetAccessRuleProtection(true, false);
                var rule = new System.Security.AccessControl.FileSystemAccessRule(
                    Environment.UserName,
                    System.Security.AccessControl.FileSystemRights.FullControl,
                    System.Security.AccessControl.AccessControlType.Allow);
                security.AddAccessRule(rule);
                info.SetAccessControl(security);
            }
            catch { /* non-fatal on restricted environments */ }
        }
    }
}
