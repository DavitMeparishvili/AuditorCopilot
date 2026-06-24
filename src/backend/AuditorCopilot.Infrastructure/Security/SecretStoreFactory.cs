using System.Runtime.InteropServices;
using AuditorCopilot.Core.Security;
using Microsoft.Extensions.Logging;

namespace AuditorCopilot.Infrastructure.Security;

/// <summary>
/// OS-matched secret-store selection + the resolution-order helper (D67, §4.6). Resolution order for a
/// provider key is <b>OS credential store → env var → config</b> (the env/config tail is the dev/CI
/// fallback the current code already uses).
/// </summary>
public static class SecretStoreFactory
{
    /// <summary>Provider key namespace, e.g. <c>llm.apikey.anthropic</c>.</summary>
    public static string KeyFor(string provider) => $"llm.apikey.{provider.ToLowerInvariant()}";

    /// <summary>Selects DPAPI on Windows, Keychain on macOS, else the dev/CI file store.</summary>
    public static ISecretStore Create(ILoggerFactory? loggerFactory = null)
    {
#pragma warning disable CA1416 // platform-specific — guarded by the runtime check
        if (RuntimeInformation.IsOSPlatform(OSPlatform.Windows))
            return new DpapiSecretStore();
        if (RuntimeInformation.IsOSPlatform(OSPlatform.OSX))
            return new KeychainSecretStore();
#pragma warning restore CA1416
        return new FileSecretStore(logger: loggerFactory?.CreateLogger(nameof(FileSecretStore)));
    }

    /// <summary>
    /// Resolves a provider's API key in the canonical order: credential store → env → config.
    /// <paramref name="envNames"/> are tried in order; <paramref name="configValue"/> is the final fallback.
    /// Returns null when nothing is set (the caller turns that into a clear ConfigurationException at use time).
    /// </summary>
    public static string? ResolveKey(
        ISecretStore store,
        string provider,
        IReadOnlyList<string> envNames,
        string? configValue)
    {
        var fromStore = store.Get(KeyFor(provider));
        if (!string.IsNullOrWhiteSpace(fromStore)) return fromStore;

        foreach (var name in envNames)
        {
            var fromEnv = Environment.GetEnvironmentVariable(name);
            if (!string.IsNullOrWhiteSpace(fromEnv)) return fromEnv;
        }

        return string.IsNullOrWhiteSpace(configValue) ? null : configValue;
    }
}
