using AuditorCopilot.Core.Agent;

namespace AuditorCopilot.Infrastructure.Llm;

/// <summary>
/// Builds the gateway for one provider on demand (§4.1). Registered once per provider in
/// <c>Program.cs</c>; the resolver invokes <see cref="Create"/> lazily — only when some preset
/// references the provider and is actually resolved. <see cref="Create"/> performs the key resolution
/// (store → env → config) and throws <see cref="Core.Models.ConfigurationException"/> when no key is
/// available, naming the missing credential.
/// </summary>
public interface ILlmGatewayProviderFactory
{
    string Provider { get; }
    ILlmGateway Create();
}

/// <summary>Delegate-backed provider factory so wiring (and tests) stay one-liners.</summary>
public sealed class LlmGatewayProviderFactory(string provider, Func<ILlmGateway> create) : ILlmGatewayProviderFactory
{
    public string Provider { get; } = provider;
    public ILlmGateway Create() => create();
}
