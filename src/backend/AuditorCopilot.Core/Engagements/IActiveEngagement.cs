namespace AuditorCopilot.Core.Engagements;

/// <summary>
/// Phase 6 (§4.6, D7A). The single active engagement, switchable at runtime. v1 runs <b>one</b>
/// engagement at a time; switching re-points the per-engagement skill scan dir and the RAG index
/// sidecar (the <b>global</b> tier is untouched). The Core seam exposes only the current roots and a
/// change notification — the Backend holds the registry + switch logic so <c>Core</c> stays
/// platform-free.
/// </summary>
public interface IActiveEngagement
{
    /// <summary>Absolute path of the currently active engagement folder.</summary>
    string CurrentRoot { get; }

    /// <summary>Per-engagement skills dir: <c>{CurrentRoot}/skills</c>.</summary>
    string CurrentSkillsDir { get; }

    /// <summary>Per-engagement RAG index sidecar: <c>{CurrentRoot}/.audit_index.db</c>.</summary>
    string CurrentIndexPath { get; }

    /// <summary>Raised with the new root after a successful switch (drives the <c>engagementChanged</c>
    /// SignalR broadcast and any in-process re-point that subscribes here).</summary>
    event Action<string>? Changed;
}

/// <summary>
/// A backend resource scoped to the active engagement (the skill scan, the RAG index path). On a
/// runtime engagement switch the <see cref="IActiveEngagement"/> owner calls <see cref="Repoint"/> on
/// every registered resource. Implementations must <b>not</b> re-embed or re-index — they only swap the
/// root they read from (§4.6 "no re-index on switch").
/// </summary>
public interface IEngagementScopedResource
{
    /// <summary>Re-point this resource at a new engagement root. Must be idempotent and cheap.</summary>
    void Repoint(string engagementRoot);
}
