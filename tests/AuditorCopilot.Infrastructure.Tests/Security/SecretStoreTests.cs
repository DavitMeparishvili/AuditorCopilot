using System.Runtime.InteropServices;
using AuditorCopilot.Core.Security;
using AuditorCopilot.Infrastructure.Security;

namespace AuditorCopilot.Infrastructure.Tests.Security;

public sealed class SecretStoreTests : IDisposable
{
    readonly string _dir;

    public SecretStoreTests()
    {
        _dir = Path.Combine(Path.GetTempPath(), "ac_secrets_" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(_dir);
    }

    // ── Native store round-trip (OS-gated; the other platform tests the fallback so there is no false green) ──

    [Fact]
    public void NativeStore_RoundTrip_SetGetOverwriteDelete()
    {
        ISecretStore store;
        if (RuntimeInformation.IsOSPlatform(OSPlatform.Windows))
        {
#pragma warning disable CA1416
            store = new DpapiSecretStore(_dir);
#pragma warning restore CA1416
        }
        else
        {
            // Not Windows → DPAPI is unavailable; exercise the documented dev/CI fallback instead.
            store = new FileSecretStore(_dir);
        }

        var key = SecretStoreFactory.KeyFor("anthropic");
        Assert.Null(store.Get(key));

        store.Set(key, "sk-test-123");
        Assert.Equal("sk-test-123", store.Get(key));

        store.Set(key, "sk-test-456"); // overwrite
        Assert.Equal("sk-test-456", store.Get(key));

        store.Delete(key);
        Assert.Null(store.Get(key));
    }

    [Fact]
    public void FileStore_RoundTrip_Universal()
    {
        var store = new FileSecretStore(_dir);
        var key = SecretStoreFactory.KeyFor("gemini");
        store.Set(key, "g-key");
        Assert.Equal("g-key", store.Get(key));
        store.Delete(key);
        Assert.Null(store.Get(key));
    }

    // ── Resolution order: store → env → config ──

    const string EnvName = "AUDITORCOPILOT_TEST_RESOLVE_KEY";

    [Fact]
    public void ResolutionOrder_PrefersStore()
    {
        var store = new FileSecretStore(_dir);
        store.Set(SecretStoreFactory.KeyFor("anthropic"), "from-store");
        Environment.SetEnvironmentVariable(EnvName, "from-env");

        var key = SecretStoreFactory.ResolveKey(store, "anthropic", [EnvName], "from-config");
        Assert.Equal("from-store", key);
    }

    [Fact]
    public void ResolutionOrder_FallsToEnv_WhenStoreEmpty()
    {
        var store = new FileSecretStore(_dir);
        Environment.SetEnvironmentVariable(EnvName, "from-env");

        var key = SecretStoreFactory.ResolveKey(store, "anthropic", [EnvName], "from-config");
        Assert.Equal("from-env", key);
    }

    [Fact]
    public void ResolutionOrder_FallsToConfig_WhenStoreAndEnvEmpty()
    {
        var store = new FileSecretStore(_dir);
        Environment.SetEnvironmentVariable(EnvName, null);

        var key = SecretStoreFactory.ResolveKey(store, "anthropic", [EnvName], "from-config");
        Assert.Equal("from-config", key);
    }

    [Fact]
    public void ResolutionOrder_ReturnsNull_WhenNothingSet()
    {
        var store = new FileSecretStore(_dir);
        Environment.SetEnvironmentVariable(EnvName, null);
        Assert.Null(SecretStoreFactory.ResolveKey(store, "anthropic", [EnvName], null));
    }

    public void Dispose()
    {
        Environment.SetEnvironmentVariable(EnvName, null);
        try { Directory.Delete(_dir, true); } catch { /* ignore */ }
    }
}
