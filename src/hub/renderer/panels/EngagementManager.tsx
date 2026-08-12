// Phase 6 (§4.5, §4.6, D7A/D78). Hub-only engagement/project manager: list, create (point at a folder),
// and switch the ACTIVE engagement. v1 keeps one active at a time. Switching re-points the backend's
// per-engagement skill scan + RAG index (the global tier persists) and is rejected while a run is active.
import React, { useState } from 'react';
import { useStore, getEngagements, registerEngagement, setActiveEngagement, dark } from '@auditorcopilot/shared';

export function EngagementManager() {
  const { engagements, activeEngagementId, setEngagements, busy } = useStore();
  const [error, setError] = useState<string | null>(null);

  const refresh = () =>
    getEngagements().then((e) => setEngagements(e.engagements, e.active)).catch(() => {});

  const pickAndAdd = async () => {
    setError(null);
    const hub = (window as Window & { acHub?: { pickFiles: () => Promise<string[]> } }).acHub;
    if (!hub) { setError('File picker unavailable'); return; }
    const paths = await hub.pickFiles();
    const folder = paths[0];
    if (!folder) return;
    const name = folder.split(/[/\\]/).filter(Boolean).pop() ?? 'Engagement';
    try {
      await registerEngagement(name, folder);
      await refresh();
    } catch (e) {
      setError((e as Error).message);
    }
  };

  const switchTo = async (id: string) => {
    setError(null);
    try {
      const r = await setActiveEngagement(id);
      useStore.getState().setActiveEngagementId(r.active);
      await refresh();
    } catch (e) {
      // Surface the RUN_ACTIVE rejection clearly (don't swap evidence under a running agent).
      setError((e as Error).message);
    }
  };

  return (
    <div style={{ padding: '8px 12px', borderBottom: `1px solid ${dark.border}` }} data-testid="engagement-manager">
      <div style={{ display: 'flex', justifyContent: 'space-between', alignItems: 'center', marginBottom: 6 }}>
        <strong style={{ fontSize: 12 }}>Engagement</strong>
        <button onClick={pickAndAdd} data-testid="add-engagement" style={btn}>+ Add</button>
      </div>
      <select
        data-testid="engagement-select"
        value={activeEngagementId ?? ''}
        disabled={busy}
        onChange={(e) => switchTo(e.target.value)}
        style={{ width: '100%', background: dark.surfaceAlt, color: dark.text, border: `1px solid ${dark.border}`, borderRadius: 2, padding: '4px 6px', fontSize: 12 }}
      >
        {engagements.length === 0 && <option value="">No engagements</option>}
        {engagements.map((e) => (
          <option key={e.id} value={e.id}>{e.name}</option>
        ))}
      </select>
      {error && <div data-testid="engagement-error" style={{ color: dark.warn, fontSize: 11, marginTop: 4 }}>{error}</div>}
    </div>
  );
}

const btn: React.CSSProperties = {
  fontSize: 11, background: 'none', border: `1px solid ${dark.border}`, color: dark.accent,
  borderRadius: 2, padding: '2px 8px', cursor: 'pointer',
};
