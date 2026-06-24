using AuditorCopilot.Backend.Services;

namespace AuditorCopilot.Backend.Tests;

/// <summary>Phase 5 (D69): FIFO run-lock queue — enqueue/position/drain/cancel + queueStatus events.</summary>
public sealed class RunLockQueueTests
{
    [Fact]
    public void FirstRun_StartsImmediately_Position0()
    {
        var svc = new RunLockService();
        var a = svc.TryAcquireOrEnqueue("a");
        Assert.True(a.Started);
        Assert.Equal(0, a.Position);
        Assert.NotNull(a.Cts);
    }

    [Fact]
    public void SecondRun_Enqueues_Position1_NotRejected()
    {
        var svc = new RunLockService();
        svc.TryAcquireOrEnqueue("a");
        var b = svc.TryAcquireOrEnqueue("b");
        Assert.False(b.Started);
        Assert.Equal(1, b.Position);
        Assert.NotNull(b.Turn); // a task that completes when promoted
    }

    [Fact]
    public async Task Release_DrainsHead_WhichThenStarts()
    {
        var svc = new RunLockService();
        var events = new List<(string, int)>();
        svc.QueuePositionChanged += (rid, pos) => events.Add((rid, pos));

        svc.TryAcquireOrEnqueue("a");
        var b = svc.TryAcquireOrEnqueue("b");

        svc.Release("a"); // promotes b

        var cts = await b.Turn!; // b proceeds with its CTS
        Assert.NotNull(cts);
        Assert.Contains(("b", 0), events); // position 0 = now running
        Assert.Equal("b", svc.GetState().ActiveRunId);
    }

    [Fact]
    public void CancelQueuedRun_RemovesAndRenumbers()
    {
        var svc = new RunLockService();
        var events = new List<(string, int)>();
        svc.QueuePositionChanged += (rid, pos) => events.Add((rid, pos));

        svc.TryAcquireOrEnqueue("a"); // active
        svc.TryAcquireOrEnqueue("b"); // pos 1
        var c = svc.TryAcquireOrEnqueue("c"); // pos 2
        Assert.Equal(2, c.Position);

        Assert.True(svc.Cancel("b")); // remove the middle queued run
        Assert.Equal(1, svc.QueueDepth);
        // c renumbered to position 1.
        Assert.Contains(("c", 1), events);
    }

    [Fact]
    public async Task CancelQueuedRun_FaultsItsTurn()
    {
        var svc = new RunLockService();
        svc.TryAcquireOrEnqueue("a");
        var b = svc.TryAcquireOrEnqueue("b");
        svc.Cancel("b");
        await Assert.ThrowsAsync<TaskCanceledException>(async () => await b.Turn!);
    }

    [Fact]
    public void CancelActiveRun_CancelsItsCts()
    {
        var svc = new RunLockService();
        var a = svc.TryAcquireOrEnqueue("a");
        Assert.True(svc.Cancel("a"));
        Assert.True(a.Cts!.IsCancellationRequested);
    }

    [Fact]
    public async Task FullDrain_RunsInFifoOrder()
    {
        var svc = new RunLockService();
        svc.TryAcquireOrEnqueue("a");
        var b = svc.TryAcquireOrEnqueue("b");
        var c = svc.TryAcquireOrEnqueue("c");

        svc.Release("a");
        await b.Turn!;
        Assert.Equal("b", svc.GetState().ActiveRunId);

        svc.Release("b");
        await c.Turn!;
        Assert.Equal("c", svc.GetState().ActiveRunId);

        svc.Release("c");
        Assert.False(svc.GetState().Busy);
    }
}
