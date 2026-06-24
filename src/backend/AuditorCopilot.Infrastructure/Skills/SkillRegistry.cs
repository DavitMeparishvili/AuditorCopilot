using System.Collections.Concurrent;
using AuditorCopilot.Core.Skills;
using Microsoft.Extensions.Logging;

namespace AuditorCopilot.Infrastructure.Skills;

/// <summary>
/// Scans global + per-engagement skill dirs, parses each <c>SKILL.md</c>, and live-reloads via a
/// debounced <see cref="FileSystemWatcher"/> (D63/D64, §4.3). Parse failures are logged + skipped and
/// never crash the watcher. <c>Id</c> is the folder name (kebab-cased) namespaced by scope
/// (<c>global:lease-workpaper</c>).
/// </summary>
public sealed class SkillRegistry : ISkillRegistry, IDisposable
{
    readonly string? _globalDir;
    readonly string? _engagementDir;
    readonly int _debounceMs;
    readonly ILogger _logger;

    readonly ConcurrentDictionary<string, Skill> _skills = new(StringComparer.OrdinalIgnoreCase);
    readonly List<FileSystemWatcher> _watchers = new();
    readonly object _scanLock = new();   // guards _skills mutation during Rescan
    readonly object _timerLock = new();  // guards _debounceTimer + _rescanPending only
    Timer? _debounceTimer;
    bool _rescanPending;

    public SkillRegistry(string? globalDir, string? engagementDir, int debounceMs, ILogger logger)
    {
        _globalDir = string.IsNullOrWhiteSpace(globalDir) ? null : globalDir;
        _engagementDir = string.IsNullOrWhiteSpace(engagementDir) ? null : engagementDir;
        _debounceMs = Math.Max(0, debounceMs);
        _logger = logger;

        Rescan();
        StartWatching(_globalDir, SkillScope.Global);
        StartWatching(_engagementDir, SkillScope.Engagement);
    }

    public IReadOnlyList<SkillMetadata> ListMetadata() =>
        _skills.Values
            .OrderBy(s => s.Id, StringComparer.Ordinal)
            .Select(s => new SkillMetadata(s.Id, s.Name, s.Description, s.Scope.ToWire()))
            .ToList();

    public Skill? Get(string id) => _skills.GetValueOrDefault(id);

    public SkillSelection GetEnabled(IReadOnlyList<string>? ids)
    {
        if (ids is not { Count: > 0 }) return SkillSelection.Empty;
        var resolved = new List<Skill>();
        foreach (var id in ids)
        {
            if (_skills.TryGetValue(id, out var skill)) resolved.Add(skill);
            else _logger.LogWarning("Skill id '{Id}' not found — dropped from the run", id);
        }
        return SkillSelection.Build(resolved);
    }

    // ── Scanning ──────────────────────────────────────────────────────────────

    void Rescan()
    {
        lock (_timerLock) { _rescanPending = false; }

        var found = new Dictionary<string, Skill>(StringComparer.OrdinalIgnoreCase);
        ScanDir(_globalDir, SkillScope.Global, found);
        ScanDir(_engagementDir, SkillScope.Engagement, found);

        lock (_scanLock)
        {
            foreach (var goneId in _skills.Keys.Where(k => !found.ContainsKey(k)).ToList())
                _skills.TryRemove(goneId, out _);
            foreach (var (id, skill) in found)
                _skills[id] = skill;
        }
    }

    void ScanDir(string? dir, SkillScope scope, Dictionary<string, Skill> sink)
    {
        if (dir is null || !Directory.Exists(dir)) return;

        foreach (var sub in Directory.EnumerateDirectories(dir))
        {
            var manifest = Path.Combine(sub, "SKILL.md");
            if (!File.Exists(manifest)) continue;

            string raw;
            try { raw = File.ReadAllText(manifest); }
            catch (IOException) { continue; } // mid-write; the next watcher event re-parses

            var folderName = Path.GetFileName(sub);
            var result = SkillManifestParser.Parse(
                raw, scope, folderName, sub,
                CollectPaths(sub, "references"),
                CollectPaths(sub, "templates"),
                CollectPaths(sub, "scripts"));

            if (!result.Ok)
            {
                _logger.LogWarning("Skipping malformed skill at {Path}: {Reason}", sub, result.RejectionReason);
                continue;
            }
            sink[result.Skill!.Id] = result.Skill!;
        }
    }

    static IReadOnlyList<string> CollectPaths(string skillDir, string subName)
    {
        var dir = Path.Combine(skillDir, subName);
        if (!Directory.Exists(dir)) return [];
        return Directory.EnumerateFiles(dir, "*", SearchOption.AllDirectories).ToList();
    }

    // ── Watching (debounced) ────────────────────────────────────────────────────

    void StartWatching(string? dir, SkillScope scope)
    {
        if (dir is null || !Directory.Exists(dir)) return;
        try
        {
            var w = new FileSystemWatcher(dir)
            {
                IncludeSubdirectories = true,
                NotifyFilter = NotifyFilters.FileName | NotifyFilters.LastWrite
                             | NotifyFilters.DirectoryName | NotifyFilters.Size,
                EnableRaisingEvents = true,
            };
            w.Changed += OnChanged;
            w.Created += OnChanged;
            w.Deleted += OnChanged;
            w.Renamed += OnChanged;
            _watchers.Add(w);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Could not watch skill dir {Dir} (scope {Scope})", dir, scope);
        }
    }

    void OnChanged(object sender, FileSystemEventArgs e)
    {
        // Debounce a burst of FSW events (Windows fires several per save) into one rescan.
        // _rescanPending prevents stacking rescans when FSW events arrive while a scan is running.
        lock (_timerLock)
        {
            if (_rescanPending) return;
            _rescanPending = true;
            _debounceTimer?.Dispose();
            _debounceTimer = new Timer(_ =>
            {
                try { Rescan(); }
                catch (Exception ex) { _logger.LogWarning(ex, "Skill rescan failed"); }
            }, null, _debounceMs, Timeout.Infinite);
        }
    }

    /// <summary>Test/diagnostic hook: force a synchronous rescan (bypasses the debounce timer).</summary>
    public void RescanNow() => Rescan();

    public void Dispose()
    {
        foreach (var w in _watchers) { w.EnableRaisingEvents = false; w.Dispose(); }
        lock (_timerLock) { _debounceTimer?.Dispose(); }
    }
}
