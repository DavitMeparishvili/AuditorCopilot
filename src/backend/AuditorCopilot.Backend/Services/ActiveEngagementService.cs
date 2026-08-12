using System.Text.Json;
using AuditorCopilot.Core.Engagements;
using Microsoft.Extensions.Logging;

namespace AuditorCopilot.Backend.Services;

/// <summary>
/// Phase 6 (§4.6, D7A). Holds the registry of engagements (persisted to <c>engagements.json</c>) and
/// the single active root, and performs the runtime switch: validate → re-point every
/// <see cref="IEngagementScopedResource"/> (skill scan + RAG index) → persist → raise
/// <see cref="Changed"/>. The <b>global</b> tier is never touched here. Switching while a run is active
/// is rejected (don't swap evidence under a running agent) by consulting the existing
/// <see cref="RunLockService"/> — no new locking.
/// </summary>
public sealed class ActiveEngagementService : IActiveEngagement
{
    public sealed record EngagementRecord(string Id, string Name, string RootPath);

    sealed record RegistryFile(string? Active, List<EngagementRecord> Engagements);

    public sealed record SwitchResult(bool Ok, string? Code, string? Message);

    readonly string _registryPath;
    readonly IReadOnlyList<IEngagementScopedResource> _resources;
    readonly RunLockService _runLock;
    readonly ILogger _logger;
    readonly object _lock = new();

    readonly List<EngagementRecord> _engagements = new();
    EngagementRecord _active;

    public event Action<string>? Changed;

    public ActiveEngagementService(
        string seedRoot,
        string registryPath,
        IEnumerable<IEngagementScopedResource> resources,
        RunLockService runLock,
        ILogger<ActiveEngagementService> logger)
    {
        _registryPath = registryPath;
        _resources = resources.ToList();
        _runLock = runLock;
        _logger = logger;

        Load(seedRoot);
        _active = _engagements.FirstOrDefault(e => e.Id == _activeId)
                  ?? _engagements[0];
    }

    string? _activeId;

    public string CurrentRoot => _active.RootPath;
    public string CurrentSkillsDir => Path.Combine(_active.RootPath, "skills");
    public string CurrentIndexPath => Path.Combine(_active.RootPath, ".audit_index.db");

    /// <summary>The registered engagements + the active id, for <c>GET /api/engagements</c>.</summary>
    public (EngagementRecord Active, IReadOnlyList<EngagementRecord> All) List()
    {
        lock (_lock) return (_active, _engagements.ToList());
    }

    /// <summary>
    /// Register an engagement by name + folder. The folder must exist and be readable. A second
    /// registration of the same root returns the existing record (idempotent on path).
    /// </summary>
    public EngagementRecord Register(string name, string rootPath)
    {
        if (string.IsNullOrWhiteSpace(rootPath) || !Directory.Exists(rootPath))
            throw new DirectoryNotFoundException($"Engagement folder does not exist or is not readable: {rootPath}");

        var full = Path.GetFullPath(rootPath);
        lock (_lock)
        {
            var existing = _engagements.FirstOrDefault(e =>
                string.Equals(Path.GetFullPath(e.RootPath), full, StringComparison.OrdinalIgnoreCase));
            if (existing != null) return existing;

            var rec = new EngagementRecord(
                Guid.NewGuid().ToString("N")[..8],
                string.IsNullOrWhiteSpace(name) ? Path.GetFileName(full.TrimEnd('/', '\\')) : name.Trim(),
                full);
            _engagements.Add(rec);
            Persist();
            return rec;
        }
    }

    /// <summary>
    /// Switch the active engagement (§4.6). Rejected with <c>RUN_ACTIVE</c> while a run holds the lock.
    /// On success: re-points every scoped resource, persists the new active id, and raises
    /// <see cref="Changed"/> (Program.cs broadcasts <c>engagementChanged</c>). No re-embed.
    /// </summary>
    public SwitchResult SetActive(string id)
    {
        var (busy, _) = _runLock.GetState();
        if (busy)
            return new SwitchResult(false, "RUN_ACTIVE",
                "An agent run is active — finish or cancel it before switching engagements.");

        string newRoot;
        lock (_lock)
        {
            var rec = _engagements.FirstOrDefault(e => e.Id == id);
            if (rec == null) return new SwitchResult(false, "NOT_FOUND", $"No engagement with id '{id}'.");
            if (rec.Id == _active.Id) return new SwitchResult(true, null, null); // no-op

            _active = rec;
            _activeId = rec.Id;
            newRoot = rec.RootPath;

            foreach (var r in _resources)
            {
                try { r.Repoint(newRoot); }
                catch (Exception ex) { _logger.LogWarning(ex, "Repoint failed for {Resource}", r.GetType().Name); }
            }
            Persist();
        }

        Changed?.Invoke(newRoot);
        return new SwitchResult(true, null, null);
    }

    // ── Persistence ──────────────────────────────────────────────────────────

    void Load(string seedRoot)
    {
        try
        {
            if (File.Exists(_registryPath))
            {
                var json = File.ReadAllText(_registryPath);
                var data = JsonSerializer.Deserialize<RegistryFile>(json, JsonOpts);
                if (data?.Engagements is { Count: > 0 })
                {
                    _engagements.AddRange(data.Engagements);
                    _activeId = data.Active;
                }
            }
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Could not read engagements registry at {Path}; seeding fresh", _registryPath);
        }

        // Always ensure the configured seed root is present + is the fallback active.
        if (!string.IsNullOrWhiteSpace(seedRoot))
        {
            var full = Path.GetFullPath(seedRoot);
            if (!_engagements.Any(e => string.Equals(Path.GetFullPath(e.RootPath), full, StringComparison.OrdinalIgnoreCase)))
            {
                var rec = new EngagementRecord("default",
                    Path.GetFileName(full.TrimEnd('/', '\\')) is { Length: > 0 } n ? n : "Engagement", full);
                _engagements.Insert(0, rec);
            }
        }

        if (_engagements.Count == 0)
            throw new InvalidOperationException("No engagements registered and no Engagement:RootPath seed configured.");

        if (_activeId == null || _engagements.All(e => e.Id != _activeId))
            _activeId = _engagements[0].Id;
    }

    void Persist()
    {
        try
        {
            var dir = Path.GetDirectoryName(_registryPath);
            if (!string.IsNullOrWhiteSpace(dir)) Directory.CreateDirectory(dir);
            var data = new RegistryFile(_activeId, _engagements);
            File.WriteAllText(_registryPath, JsonSerializer.Serialize(data, JsonOpts));
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Could not persist engagements registry to {Path}", _registryPath);
        }
    }

    static readonly JsonSerializerOptions JsonOpts = new(JsonSerializerDefaults.Web) { WriteIndented = true };
}
