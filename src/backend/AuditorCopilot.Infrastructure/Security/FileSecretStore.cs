using System.Text;
using AuditorCopilot.Core.Security;
using Microsoft.Extensions.Logging;

namespace AuditorCopilot.Infrastructure.Security;

/// <summary>
/// Dev/CI fallback secret store for non-Windows/non-macOS hosts (§4.6). <b>Not encrypted</b> — it base64s
/// the value to a file purely so the app's resolution-order path works on Linux/CI. Logs a clear warning
/// on every write so it is never mistaken for the DPAPI/Keychain custody guarantee.
/// </summary>
public sealed class FileSecretStore : ISecretStore
{
    readonly string _dir;
    readonly ILogger? _logger;

    public FileSecretStore(string? baseDir = null, ILogger? logger = null)
    {
        _logger = logger;
        var root = baseDir
            ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "AuditorCopilot");
        _dir = Path.Combine(root, "secrets");
        Directory.CreateDirectory(_dir);
    }

    string PathFor(string key) => Path.Combine(_dir, SafeName(key) + ".b64");

    public string? Get(string key)
    {
        var path = PathFor(key);
        if (!File.Exists(path)) return null;
        try { return Encoding.UTF8.GetString(Convert.FromBase64String(File.ReadAllText(path))); }
        catch { return null; }
    }

    public void Set(string key, string value)
    {
        _logger?.LogWarning(
            "FileSecretStore is NOT encrypted — only for dev/CI on non-native OS. Use DPAPI/Keychain in production.");
        File.WriteAllText(PathFor(key), Convert.ToBase64String(Encoding.UTF8.GetBytes(value)));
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
