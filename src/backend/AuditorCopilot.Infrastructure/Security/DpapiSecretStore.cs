using System.Runtime.Versioning;
using System.Security.Cryptography;
using System.Text;
using AuditorCopilot.Core.Security;

namespace AuditorCopilot.Infrastructure.Security;

/// <summary>
/// Windows secret store (D67, §4.6): <see cref="ProtectedData"/> with
/// <see cref="DataProtectionScope.CurrentUser"/>, ciphertext written to
/// <c>%LOCALAPPDATA%/AuditorCopilot/secrets/&lt;key&gt;.bin</c>. Per-user; not portable to another
/// user/machine. Honest threat model (§3.6): a native process running as the same user can still call
/// DPAPI as that user — this defends the disk and against casual inspection, not same-user malware.
/// </summary>
[SupportedOSPlatform("windows")]
public sealed class DpapiSecretStore : ISecretStore
{
    readonly string _dir;

    public DpapiSecretStore(string? baseDir = null)
    {
        var root = baseDir
            ?? Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        _dir = Path.Combine(root, "AuditorCopilot", "secrets");
        Directory.CreateDirectory(_dir);
    }

    string PathFor(string key) => Path.Combine(_dir, SafeName(key) + ".bin");

    public string? Get(string key)
    {
        var path = PathFor(key);
        if (!File.Exists(path)) return null;
        try
        {
            var cipher = File.ReadAllBytes(path);
            var plain = ProtectedData.Unprotect(cipher, null, DataProtectionScope.CurrentUser);
            return Encoding.UTF8.GetString(plain);
        }
        catch
        {
            // Corrupt or written by a different user → treat as not set.
            return null;
        }
    }

    public void Set(string key, string value)
    {
        var cipher = ProtectedData.Protect(
            Encoding.UTF8.GetBytes(value), null, DataProtectionScope.CurrentUser);
        File.WriteAllBytes(PathFor(key), cipher);
    }

    public void Delete(string key)
    {
        var path = PathFor(key);
        if (File.Exists(path)) File.Delete(path);
    }

    static string SafeName(string key)
    {
        var sb = new StringBuilder(key.Length);
        foreach (var ch in key)
            sb.Append(char.IsLetterOrDigit(ch) || ch is '.' or '-' or '_' ? ch : '_');
        return sb.ToString();
    }
}
