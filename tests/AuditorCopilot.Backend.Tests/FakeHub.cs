using AuditorCopilot.Backend.Hubs;
using Microsoft.AspNetCore.SignalR;

namespace AuditorCopilot.Backend.Tests;

/// <summary>Records SignalR sends so controller tests can assert which events fired.</summary>
public sealed class FakeHubContext : IHubContext<SessionHub>
{
    public readonly List<(string Method, object?[] Args)> Sent = [];
    public IHubClients Clients { get; }
    public IGroupManager Groups { get; } = new FakeGroups();

    public FakeHubContext() => Clients = new FakeClients(Sent);

    sealed class FakeClients(List<(string, object?[])> sent) : IHubClients
    {
        readonly IClientProxy _proxy = new FakeProxy(sent);
        public IClientProxy All => _proxy;
        public IClientProxy AllExcept(IReadOnlyList<string> e) => _proxy;
        public IClientProxy Client(string c) => _proxy;
        public IClientProxy Clients(IReadOnlyList<string> c) => _proxy;
        public IClientProxy Group(string g) => _proxy;
        public IClientProxy Groups(IReadOnlyList<string> g) => _proxy;
        public IClientProxy GroupExcept(string g, IReadOnlyList<string> e) => _proxy;
        public IClientProxy User(string u) => _proxy;
        public IClientProxy Users(IReadOnlyList<string> u) => _proxy;
    }

    sealed class FakeProxy(List<(string, object?[])> sent) : IClientProxy
    {
        public Task SendCoreAsync(string method, object?[] args, CancellationToken ct = default)
        {
            sent.Add((method, args));
            return Task.CompletedTask;
        }
    }

    sealed class FakeGroups : IGroupManager
    {
        public Task AddToGroupAsync(string c, string g, CancellationToken ct = default) => Task.CompletedTask;
        public Task RemoveFromGroupAsync(string c, string g, CancellationToken ct = default) => Task.CompletedTask;
    }
}
