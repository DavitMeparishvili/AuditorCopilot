using AuditorCopilot.Backend.Api;
using AuditorCopilot.Backend.Services;
using AuditorCopilot.Core.Engagements;
using AuditorCopilot.Infrastructure.Skills;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Logging.Abstractions;

namespace AuditorCopilot.Backend.Tests;

/// <summary>
/// Phase 6 (§4.6, T-641). A runtime engagement switch re-points the per-engagement skill scan + the
/// RAG index sidecar; the global tier is untouched; <c>engagementChanged</c> is raised; switching while
/// a run is active is rejected; no re-embed happens. The skill registry is the real one (so the
/// re-point is verified end-to-end, not against a mock).
/// </summary>
public sealed class EngagementSwitchTests : IDisposable
{
    sealed class SpyResource : IEngagementScopedResource
    {
        public string? LastRoot;
        public int Calls;
        public void Repoint(string engagementRoot) { LastRoot = engagementRoot; Calls++; }
    }

    readonly string _tmp;
    readonly string _globalSkills;
    readonly string _clientA;
    readonly string _clientB;
    readonly string _registryPath;

    public EngagementSwitchTests()
    {
        _tmp = Path.Combine(Path.GetTempPath(), "ac_p6_" + Guid.NewGuid().ToString("N")[..8]);
        _globalSkills = Path.Combine(_tmp, "global-skills");
        _clientA = Path.Combine(_tmp, "ClientA");
        _clientB = Path.Combine(_tmp, "ClientB");
        _registryPath = Path.Combine(_tmp, "engagements.json");

        WriteSkill(Path.Combine(_globalSkills, "lease-workpaper"), "Lease WP", "build a lease workpaper");
        WriteSkill(Path.Combine(_clientA, "skills", "client-a-checklist"), "A Checklist", "client A only");
        WriteSkill(Path.Combine(_clientB, "skills", "client-b-checklist"), "B Checklist", "client B only");
    }

    static void WriteSkill(string dir, string name, string desc)
    {
        Directory.CreateDirectory(dir);
        File.WriteAllText(Path.Combine(dir, "SKILL.md"),
            $"---\nname: {name}\ndescription: {desc}\n---\nDo the thing.\n");
    }

    (ActiveEngagementService svc, SkillRegistry skills, SpyResource spy, RunLockService runLock)
        Build()
    {
        var skills = new SkillRegistry(_globalSkills, Path.Combine(_clientA, "skills"), 0,
            NullLogger<SkillRegistry>.Instance);
        var spy = new SpyResource();
        var runLock = new RunLockService();
        var svc = new ActiveEngagementService(
            _clientA, _registryPath,
            new IEngagementScopedResource[] { skills, spy },
            runLock, NullLogger<ActiveEngagementService>.Instance);
        return (svc, skills, spy, runLock);
    }

    [Fact]
    public void Seeds_The_Configured_Root_As_Active()
    {
        var (svc, _, _, _) = Build();
        var (active, all) = svc.List();
        Assert.Equal(Path.GetFullPath(_clientA), Path.GetFullPath(active.RootPath));
        Assert.Contains(all, e => Path.GetFullPath(e.RootPath) == Path.GetFullPath(_clientA));
    }

    [Fact]
    public void SetActive_Repoints_Skill_Scan_And_Index_GlobalTier_Untouched()
    {
        var (svc, skills, spy, _) = Build();
        var changedRoot = "";
        svc.Changed += r => changedRoot = r;

        // Before switch: global + ClientA skills are live; ClientB's are not.
        var before = skills.ListMetadata().Select(m => m.Id).ToList();
        Assert.Contains("global:lease-workpaper", before);
        Assert.Contains("engagement:client-a-checklist", before);
        Assert.DoesNotContain("engagement:client-b-checklist", before);

        var b = svc.Register("Client B", _clientB);
        var result = svc.SetActive(b.Id);
        Assert.True(result.Ok);

        // Skill scan re-pointed to ClientB; global tier still present (untouched).
        var after = skills.ListMetadata().Select(m => m.Id).ToList();
        Assert.Contains("global:lease-workpaper", after);           // global persists
        Assert.Contains("engagement:client-b-checklist", after);    // new engagement live
        Assert.DoesNotContain("engagement:client-a-checklist", after); // old engagement gone
        Assert.Equal(Path.Combine(_clientB, "skills"), skills.EngagementDir);

        // RAG index sidecar re-pointed; spy resource re-pointed to the new root.
        Assert.Equal(Path.Combine(_clientB, ".audit_index.db"), svc.CurrentIndexPath);
        Assert.Equal(Path.GetFullPath(_clientB), Path.GetFullPath(spy.LastRoot!));
        Assert.Equal(1, spy.Calls);

        // engagementChanged broadcast fired with the new root.
        Assert.Equal(Path.GetFullPath(_clientB), Path.GetFullPath(changedRoot));
    }

    [Fact]
    public void SetActive_DuringActiveRun_IsRejected()
    {
        var (svc, _, spy, runLock) = Build();
        var b = svc.Register("Client B", _clientB);

        // A run holds the lock → switch must be rejected without re-pointing anything.
        runLock.TryAcquireOrEnqueue("run-1");
        var result = svc.SetActive(b.Id);

        Assert.False(result.Ok);
        Assert.Equal("RUN_ACTIVE", result.Code);
        Assert.Equal(0, spy.Calls);
        Assert.Equal(Path.GetFullPath(_clientA), Path.GetFullPath(svc.List().Active.RootPath));

        // After the run releases, the switch succeeds.
        runLock.Release("run-1");
        Assert.True(svc.SetActive(b.Id).Ok);
    }

    [Fact]
    public void Register_NonexistentFolder_Throws()
    {
        var (svc, _, _, _) = Build();
        Assert.Throws<DirectoryNotFoundException>(() =>
            svc.Register("Ghost", Path.Combine(_tmp, "does-not-exist")));
    }

    [Fact]
    public void Controller_List_And_SetActive_Wire_To_Service()
    {
        var (svc, _, _, _) = Build();
        var ctrl = new EngagementsController(svc);

        var list = Assert.IsType<OkObjectResult>(ctrl.List());
        Assert.NotNull(list.Value);

        var reg = Assert.IsType<OkObjectResult>(
            ctrl.Register(new RegisterEngagementRequest { Name = "Client B", RootPath = _clientB }));
        var id = (string)reg.Value!.GetType().GetProperty("id")!.GetValue(reg.Value)!;

        var put = Assert.IsType<OkObjectResult>(
            ctrl.SetActive(new SetActiveEngagementRequest { Id = id }));
        Assert.NotNull(put.Value);
        Assert.Equal(Path.GetFullPath(_clientB), Path.GetFullPath(svc.List().Active.RootPath));
    }

    [Fact]
    public void Controller_SetActive_UnknownId_Returns404()
    {
        var (svc, _, _, _) = Build();
        var ctrl = new EngagementsController(svc);
        var res = ctrl.SetActive(new SetActiveEngagementRequest { Id = "nope" });
        Assert.IsType<NotFoundObjectResult>(res);
    }

    public void Dispose()
    {
        try { Directory.Delete(_tmp, recursive: true); } catch { /* best effort */ }
    }
}
