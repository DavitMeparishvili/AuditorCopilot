using System.Text.Json;
using AuditorCopilot.Backend.Api;
using AuditorCopilot.Backend.Hubs;
using AuditorCopilot.Backend.Services;
using AuditorCopilot.Core.Agent;
using AuditorCopilot.Core.Models;
using AuditorCopilot.Core.Skills;
using AuditorCopilot.Infrastructure.Audit;
using AuditorCopilot.Infrastructure.Llm;
using AuditorCopilot.Infrastructure.Security;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace AuditorCopilot.Backend.Tests;

public sealed class Phase5ControllerTests : IDisposable
{
    sealed class FakeGateway : ILlmGateway
    {
        public bool Reachable = true;
        public Task<LlmTurnResult> CompleteAsync(LlmRequest r, CancellationToken ct) =>
            Task.FromResult(new LlmTurnResult([], "ok", TokenUsage.Zero));
        public Task<bool> IsReachableAsync(CancellationToken ct) => Task.FromResult(Reachable);
    }

    sealed class FakeResolver(ILlmGateway gw) : ILlmGatewayResolver
    {
        public IReadOnlyList<ModelPreset> Presets { get; } =
        [
            new ModelPreset { Id = "claude-fast", DisplayName = "Claude (fast)", Provider = "anthropic", ModelId = "claude-sonnet-4-6" },
            new ModelPreset { Id = "gemini-flash", DisplayName = "Gemini Flash", Provider = "gemini", ModelId = "gemini-2.0-flash" },
        ];
        public string DefaultPresetId => "claude-fast";
        public ResolvedGateway Resolve(string? presetId) =>
            new(gw, "claude-sonnet-4-6", LlmRequestSettings.Default, presetId ?? "claude-fast", "anthropic");
    }

    sealed class FakeSkillRegistry : ISkillRegistry
    {
        public IReadOnlyList<SkillMetadata> ListMetadata() =>
            [new("global:lease-workpaper", "Lease WP", "build a lease workpaper", "global")];
        public Skill? Get(string id) => null;
        public SkillSelection GetEnabled(IReadOnlyList<string>? ids) => SkillSelection.Empty;
    }

    readonly string _dir;
    readonly FileSecretStore _store;

    public Phase5ControllerTests()
    {
        _dir = Path.Combine(Path.GetTempPath(), "ac_p5_" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(_dir);
        _store = new FileSecretStore(_dir);
    }

    static string Json(object? value) => JsonSerializer.Serialize(value);

    // ── ModelsController ──

    [Fact]
    public void Models_ReturnsPresets_NoSecrets()
    {
        var ctrl = new ModelsController(new FakeResolver(new FakeGateway()));
        var ok = Assert.IsType<OkObjectResult>(ctrl.Get());
        var json = Json(ok.Value);
        Assert.Contains("claude-fast", json);
        Assert.Contains("gemini-flash", json);
        Assert.Contains("defaultPresetId", json);
        Assert.DoesNotContain("apikey", json.ToLowerInvariant());
        Assert.DoesNotContain("endpoint", json.ToLowerInvariant());
    }

    // ── SkillsController ──

    [Fact]
    public void Skills_ReturnsMetadataOnly()
    {
        var ctrl = new SkillsController(new FakeSkillRegistry());
        var ok = Assert.IsType<OkObjectResult>(ctrl.Get());
        var json = Json(ok.Value);
        Assert.Contains("global:lease-workpaper", json);
        Assert.Contains("build a lease workpaper", json);
        // No instructions are exposed by the metadata endpoint.
        Assert.DoesNotContain("InstructionsText", json);
    }

    // ── SettingsController (write-only key) ──

    SettingsController Settings() => new(_store, new FakeResolver(new FakeGateway()));

    [Fact]
    public void SetKey_Stores_NeverEchoesKey()
    {
        var ctrl = Settings();
        var ok = Assert.IsType<OkObjectResult>(ctrl.SetKey(new SetLlmKeyRequest { Provider = "anthropic", ApiKey = "sk-super-secret" }));
        var json = Json(ok.Value);
        Assert.Contains("configured", json);
        Assert.DoesNotContain("sk-super-secret", json);
        // The key actually landed in the store.
        Assert.Equal("sk-super-secret", _store.Get(SecretStoreFactory.KeyFor("anthropic")));
    }

    [Fact]
    public void KeyStatus_ReturnsBooleansOnly()
    {
        _store.Set(SecretStoreFactory.KeyFor("anthropic"), "k");
        var ctrl = Settings();
        var ok = Assert.IsType<OkObjectResult>(ctrl.Status());
        var json = Json(ok.Value);
        Assert.Contains("anthropic", json);
        Assert.Contains("gemini", json);
        Assert.Contains("true", json);   // anthropic configured
        Assert.Contains("false", json);  // gemini not configured
        Assert.DoesNotContain("\"k\"", json);
    }

    [Fact]
    public void DeleteKey_Clears()
    {
        _store.Set(SecretStoreFactory.KeyFor("anthropic"), "k");
        var ctrl = Settings();
        Assert.IsType<OkObjectResult>(ctrl.DeleteKey("anthropic"));
        Assert.Null(_store.Get(SecretStoreFactory.KeyFor("anthropic")));
    }

    [Fact]
    public void SetKey_MissingFields_BadRequest()
    {
        var ctrl = Settings();
        Assert.IsType<BadRequestObjectResult>(ctrl.SetKey(new SetLlmKeyRequest { Provider = "", ApiKey = "" }));
    }

    // ── Offline health probe (LlmHealthService) ──

    LlmHealthService Health(FakeGateway gw, FakeHubContext hub) =>
        new(new FakeResolver(gw), hub, Options.Create(new LlmOptions()), NullLogger<LlmHealthService>.Instance);

    [Fact]
    public async Task Probe_Offline_FlipsState_AndEmitsLlmStatus()
    {
        var gw = new FakeGateway { Reachable = false };
        var hub = new FakeHubContext();
        var svc = Health(gw, hub);

        var online = await svc.ProbeOnceAsync(default);
        Assert.False(online);
        Assert.False(svc.Online);
        Assert.Contains(hub.Sent, s => s.Method == SessionHubEvents.LlmStatus);
    }

    [Fact]
    public async Task Probe_Transition_OnlineThenOffline_EmitsTwice()
    {
        var gw = new FakeGateway { Reachable = true };
        var hub = new FakeHubContext();
        var svc = Health(gw, hub);

        await svc.ProbeOnceAsync(default);  // unknown → online (emit)
        Assert.True(svc.Online);
        gw.Reachable = false;
        await svc.ProbeOnceAsync(default);  // online → offline (emit)
        Assert.False(svc.Online);

        Assert.Equal(2, hub.Sent.Count(s => s.Method == SessionHubEvents.LlmStatus));
    }

    [Fact]
    public async Task LlmHealthController_ReflectsProbeState()
    {
        var gw = new FakeGateway { Reachable = false };
        var hub = new FakeHubContext();
        var svc = Health(gw, hub);
        await svc.ProbeOnceAsync(default);

        var auditOpts = Options.Create(new AuditOptions { DbPath = Path.Combine(_dir, "audit.db") });
        using var audit = new AuditStore(auditOpts, NullLogger<AuditStore>.Instance);
        var ctrl = new HealthController(audit, new FakeResolver(gw), svc, NullLogger<HealthController>.Instance);

        var ok = Assert.IsType<OkObjectResult>(ctrl.LlmHealth());
        Assert.Contains("false", Json(ok.Value)); // online:false
    }

    public void Dispose()
    {
        SqliteConnectionCleanup();
        try { Directory.Delete(_dir, true); } catch { /* ignore */ }
    }

    static void SqliteConnectionCleanup() => Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
}
