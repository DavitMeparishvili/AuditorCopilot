namespace AuditorCopilot.Core.Security;

/// <summary>
/// BYO-key custody seam (D67, §11.3). Keys are namespaced per provider, e.g.
/// <c>llm.apikey.anthropic</c>. Implementations write to the OS credential store (DPAPI on Windows,
/// Keychain on macOS), never plaintext on disk, and never return the value through the API.
/// </summary>
public interface ISecretStore
{
    string? Get(string key);
    void Set(string key, string value);
    void Delete(string key);
}
