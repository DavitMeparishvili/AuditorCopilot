namespace AuditorCopilot.Backend.Services;

/// <summary>
/// FIFO run-lock queue (D69, §4.7). One active run per session; further requests are <b>enqueued</b>
/// (not hard-rejected) and the requester sees its 1-based position. Releasing the active run promotes
/// the head; cancelling a queued run removes it and renumbers. Approvals/commits never acquire the lock
/// (the commit endpoint takes no lock). <see cref="QueuePositionChanged"/> drives the
/// <c>queueStatus</c> SignalR event (position 0 = now running).
/// </summary>
public sealed class RunLockService
{
    sealed class Waiter(string runId)
    {
        public string RunId { get; } = runId;
        public CancellationTokenSource Cts { get; } = new();
        public TaskCompletionSource<CancellationTokenSource> Turn { get; } =
            new(TaskCreationOptions.RunContinuationsAsynchronously);
    }

    string? _activeRunId;
    CancellationTokenSource? _activeCts;
    readonly LinkedList<Waiter> _queue = new();
    readonly object _lock = new();

    /// <summary>Raised with (runId, position). position 0 = promoted to active/running.</summary>
    public event Action<string, int>? QueuePositionChanged;

    public sealed record AcquireResult(
        bool Started,
        int Position,
        CancellationTokenSource? Cts,
        Task<CancellationTokenSource>? Turn);

    /// <summary>
    /// Acquire the lock if idle (Started=true, Position=0, Cts set), otherwise enqueue (Started=false,
    /// Position=N≥1, Turn = a task that completes with the CTS when this run is promoted to active).
    /// </summary>
    public AcquireResult TryAcquireOrEnqueue(string runId)
    {
        lock (_lock)
        {
            if (_activeRunId == null)
            {
                _activeCts = new CancellationTokenSource();
                _activeRunId = runId;
                return new AcquireResult(true, 0, _activeCts, null);
            }

            var waiter = new Waiter(runId);
            _queue.AddLast(waiter);
            var position = _queue.Count; // 1-based: behind the active run
            return new AcquireResult(false, position, null, waiter.Turn.Task);
        }
    }

    /// <summary>Release the active run and promote the queue head (which then starts). Idempotent.</summary>
    public void Release(string runId)
    {
        Waiter? promoted = null;
        List<(string RunId, int Position)> renumbered = new();

        lock (_lock)
        {
            if (_activeRunId != runId) return;
            _activeCts?.Dispose();
            _activeCts = null;
            _activeRunId = null;

            if (_queue.First is { } head)
            {
                _queue.RemoveFirst();
                promoted = head.Value;
                _activeRunId = promoted.RunId;
                _activeCts = promoted.Cts;
                renumbered = SnapshotQueuePositions();
            }
        }

        if (promoted != null)
        {
            // Hand the promoted run its CTS so its waiting background task proceeds.
            promoted.Turn.TrySetResult(promoted.Cts);
            QueuePositionChanged?.Invoke(promoted.RunId, 0);
            foreach (var (rid, pos) in renumbered)
                QueuePositionChanged?.Invoke(rid, pos);
        }
    }

    /// <summary>Cancel an active run (cancels its CTS) or remove a queued run (renumbering the rest).</summary>
    public bool Cancel(string runId)
    {
        Waiter? removed = null;
        List<(string RunId, int Position)> renumbered = new();

        lock (_lock)
        {
            if (_activeRunId == runId)
            {
                _activeCts?.Cancel();
                return true;
            }

            var node = _queue.First;
            while (node != null)
            {
                if (node.Value.RunId == runId) { removed = node.Value; _queue.Remove(node); break; }
                node = node.Next;
            }
            if (removed == null) return false;
            renumbered = SnapshotQueuePositions();
        }

        removed.Turn.TrySetCanceled();
        foreach (var (rid, pos) in renumbered)
            QueuePositionChanged?.Invoke(rid, pos);
        return true;
    }

    /// <summary>Backward-compatible alias for the cancel endpoint.</summary>
    public bool TryCancel(string runId) => Cancel(runId);

    public (bool Busy, string? ActiveRunId) GetState()
    {
        lock (_lock) return (_activeRunId != null, _activeRunId);
    }

    /// <summary>Current 1-based queue depth (excludes the active run). For diagnostics/tests.</summary>
    public int QueueDepth
    {
        get { lock (_lock) return _queue.Count; }
    }

    List<(string, int)> SnapshotQueuePositions()
    {
        var list = new List<(string, int)>();
        var i = 1;
        foreach (var w in _queue) list.Add((w.RunId, i++));
        return list;
    }
}
