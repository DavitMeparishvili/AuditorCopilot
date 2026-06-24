import React from 'react';
import { useStore } from '../store/useStore';

const styles: Record<string, React.CSSProperties> = {
  wrap: { display: 'inline-flex', alignItems: 'center', gap: 4, fontSize: 12 },
  select: {
    border: '1px solid #8A8886',
    borderRadius: 2,
    padding: '3px 6px',
    fontSize: 12,
    background: '#fff',
    maxWidth: 180,
  },
};

/**
 * Phase 5 (§4.11): preset dropdown in the chat bar. The selection is sent as `presetId` on each chat
 * request and persists across sends (mid-session switching). Disabled while a run is active for this
 * surface — the in-flight run keeps its preset; the next send uses the new pick.
 */
export function ModelSwitcher() {
  const { presets, selectedPresetId, setSelectedPresetId, busy } = useStore();

  if (presets.length === 0) return null;

  return (
    <span style={styles.wrap}>
      <label htmlFor="model-switcher" style={{ color: '#605E5C' }}>
        Model
      </label>
      <select
        id="model-switcher"
        data-testid="model-switcher"
        style={{ ...styles.select, opacity: busy ? 0.6 : 1 }}
        value={selectedPresetId ?? ''}
        disabled={busy}
        onChange={(e) => setSelectedPresetId(e.target.value)}
        aria-label="Model preset"
      >
        {presets.map((p) => (
          <option key={p.id} value={p.id}>
            {p.displayName}
          </option>
        ))}
      </select>
    </span>
  );
}
