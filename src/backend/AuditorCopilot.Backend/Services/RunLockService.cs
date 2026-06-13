namespace AuditorCopilot.Backend.Services;

/// <summary>Minimal single-slot run lock. Phase 5 will add a queue.</summary>
public sealed class RunLockService
{
    string? _activeRunId;
    CancellationTokenSource? _activeCts;
    readonly object _lock = new();

    public bool TryAcquire(string runId, out CancellationTokenSource cts)
    {
        lock (_lock)
        {
            if (_activeRunId != null)
            {
                cts = null!;
                return false;
            }
            _activeCts = new CancellationTokenSource();
            _activeRunId = runId;
            cts = _activeCts;
            return true;
        }
    }

    public void Release(string runId)
    {
        lock (_lock)
        {
            if (_activeRunId == runId)
            {
                _activeCts?.Dispose();
                _activeCts = null;
                _activeRunId = null;
            }
        }
    }

    public bool TryCancel(string runId)
    {
        lock (_lock)
        {
            if (_activeRunId != runId) return false;
            _activeCts?.Cancel();
            return true;
        }
    }

    public (bool Busy, string? ActiveRunId) GetState()
    {
        lock (_lock) return (_activeRunId != null, _activeRunId);
    }
}
