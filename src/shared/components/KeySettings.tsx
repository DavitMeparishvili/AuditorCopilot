import React, { useEffect, useState } from 'react';
import { useStore } from '../state/store';
import type { KeyStatus } from '../types';

const styles: Record<string, React.CSSProperties> = {
  panel: { padding: '6px 12px', borderBottom: '1px solid #EDEBE9', fontSize: 12 },
  header: { fontWeight: 600, color: '#323130', marginBottom: 4 },
  row: { display: 'flex', alignItems: 'center', gap: 6, padding: '2px 0' },
  input: { flex: 1, border: '1px solid #8A8886', borderRadius: 2, padding: '3px 6px', fontSize: 12 },
  btn: { padding: '3px 10px', fontSize: 12, border: 'none', borderRadius: 2, background: '#0078D4', color: '#fff', cursor: 'pointer' },
  status: { fontSize: 11, whiteSpace: 'nowrap' },
};

/**
 * Phase 5 (§4.11): write-only API-key field per provider + a "configured ✓ / not set" status. Submitting
 * calls PUT /api/settings/llm-key; the key is never rendered back (D67).
 *
 * Phase 6 (§4.1, D71): the fetch + save are injected (`loadStatus`/`saveKey`) so the component is
 * surface-agnostic. One backend = one credential store; a key set from either surface works in both.
 */
export function KeySettings({
  loadStatus,
  saveKey,
}: {
  loadStatus?: () => Promise<KeyStatus[]>;
  saveKey?: (provider: string, apiKey: string) => Promise<void>;
}) {
  const { keyStatus, setKeyStatus } = useStore();
  const [drafts, setDrafts] = useState<Record<string, string>>({});

  const refresh = () => {
    if (!loadStatus) return;
    loadStatus().then(setKeyStatus).catch(() => { /* surfaced by health */ });
  };

  useEffect(() => { refresh(); }, []); // eslint-disable-line react-hooks/exhaustive-deps

  const save = async (provider: string) => {
    const key = (drafts[provider] ?? '').trim();
    if (!key || !saveKey) return;
    await saveKey(provider, key);
    setDrafts((d) => ({ ...d, [provider]: '' })); // clear the field; never keep the key in state
    refresh();
  };

  if (keyStatus.length === 0) return null;

  return (
    <div style={styles.panel} data-testid="key-settings">
      <div style={styles.header}>API keys</div>
      {keyStatus.map((k) => (
        <div key={k.provider} style={styles.row} data-testid={`key-row-${k.provider}`}>
          <span style={{ width: 70 }}>{k.provider}</span>
          <input
            type="password"
            style={styles.input}
            placeholder={k.configured ? '•••• configured' : 'paste API key'}
            value={drafts[k.provider] ?? ''}
            onChange={(e) => setDrafts((d) => ({ ...d, [k.provider]: e.target.value }))}
            aria-label={`${k.provider} API key`}
            data-testid={`key-input-${k.provider}`}
          />
          <button
            type="button"
            style={styles.btn}
            onClick={() => save(k.provider)}
            data-testid={`key-save-${k.provider}`}
          >
            Save
          </button>
          <span
            style={{ ...styles.status, color: k.configured ? '#107C10' : '#A19F9D' }}
            data-testid={`key-status-${k.provider}`}
          >
            {k.configured ? 'configured ✓' : 'not set'}
          </span>
        </div>
      ))}
    </div>
  );
}
