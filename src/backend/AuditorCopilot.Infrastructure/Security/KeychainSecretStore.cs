using System.Diagnostics;
using System.Runtime.Versioning;
using AuditorCopilot.Core.Security;

namespace AuditorCopilot.Infrastructure.Security;

/// <summary>
/// macOS secret store (D67, §4.6): shells the <c>security</c> CLI under service name
/// <c>com.auditorcopilot</c>. Per-user login keychain. Honest threat model (§3.6) identical to DPAPI.
/// </summary>
[SupportedOSPlatform("macos")]
public sealed class KeychainSecretStore : ISecretStore
{
    const string Service = "com.auditorcopilot";

    public string? Get(string key)
    {
        var (code, stdout, _) = Run("find-generic-password", "-s", Service, "-a", key, "-w");
        if (code != 0) return null;
        var trimmed = stdout.TrimEnd('\n', '\r');
        return string.IsNullOrEmpty(trimmed) ? null : trimmed;
    }

    public void Set(string key, string value)
    {
        // -U updates if it already exists; -w supplies the secret value.
        Run("add-generic-password", "-U", "-s", Service, "-a", key, "-w", value);
    }

    public void Delete(string key)
    {
        Run("delete-generic-password", "-s", Service, "-a", key);
    }

    static (int Code, string Stdout, string Stderr) Run(params string[] args)
    {
        var psi = new ProcessStartInfo("security")
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
        };
        foreach (var a in args) psi.ArgumentList.Add(a);

        using var p = Process.Start(psi)!;
        var stdout = p.StandardOutput.ReadToEnd();
        var stderr = p.StandardError.ReadToEnd();
        p.WaitForExit();
        return (p.ExitCode, stdout, stderr);
    }
}
