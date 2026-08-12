import React from 'react';
import { useStore } from '../state/store';
import type { RunMode } from '../types';
import { light, type ThemeTokens } from '../theme/tokens';

const seg = (active: boolean, theme: ThemeTokens): React.CSSProperties => ({
  padding: '3px 10px',
  fontSize: 12,
  border: `1px solid ${theme.name === 'dark' ? theme.border : '#8A8886'}`,
  background: active ? theme.accent : theme.name === 'dark' ? theme.surfaceAlt : '#fff',
  color: active ? (theme.name === 'dark' ? '#0A0A0A' : '#fff') : theme.text,
  fontWeight: active ? 600 : 500,
  cursor: 'pointer',
});

/**
 * Phase 5 (§4.11): agent/chat segmented control. Sends `mode`. In chat mode the diff-card region is
 * hidden (write tools are withheld server-side, D62); in agent mode the Cancel control + narration
 * behave as today.
 */
export function ModeToggle({ theme = light }: { theme?: ThemeTokens }) {
  const { mode, setMode, busy } = useStore();

  const pick = (m: RunMode) => {
    if (!busy) setMode(m);
  };

  return (
    <span style={{ display: 'inline-flex' }} role="group" aria-label="Run mode" data-testid="mode-toggle">
      <button
        type="button"
        data-testid="mode-agent"
        aria-pressed={mode === 'agent'}
        style={{ ...seg(mode === 'agent', theme), borderRadius: '2px 0 0 2px', opacity: busy ? 0.6 : 1 }}
        onClick={() => pick('agent')}
        disabled={busy}
      >
        Agent
      </button>
      <button
        type="button"
        data-testid="mode-chat"
        aria-pressed={mode === 'chat'}
        style={{ ...seg(mode === 'chat', theme), borderRadius: '0 2px 2px 0', borderLeft: 'none', opacity: busy ? 0.6 : 1 }}
        onClick={() => pick('chat')}
        disabled={busy}
      >
        Chat
      </button>
    </span>
  );
}
