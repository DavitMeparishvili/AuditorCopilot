import React, { useState } from 'react';
import { useStore } from '../state/store';
import type { SelectionPayload } from '../api/client';
import { ModelSwitcher } from './ModelSwitcher';
import { ModeToggle } from './ModeToggle';
import { light, type ThemeTokens } from '../theme/tokens';

/** The few side-effecting actions the chat panel needs, injected per surface so the component itself
 * stays free of Office.js/Electron (§4.1, D71). The add-in wires Excel's `captureSelection`; the hub
 * wires an empty-selection stub (no workbook). Both wire the shared `postChat`/`cancelRun`. */
export interface ChatActions {
  captureSelection: () => Promise<Omit<SelectionPayload, 'hasHeaders'>>;
  postChat: (payload: {
    prompt: string;
    selection: SelectionPayload;
    history?: { role: 'user' | 'assistant'; content: string }[];
    presetId?: string;
    mode?: 'agent' | 'chat';
    enabledSkillIds?: string[];
  }) => Promise<{ run_id: string; queued?: boolean; position?: number }>;
  cancelRun: (runId: string) => Promise<void>;
}

const styles: Record<string, React.CSSProperties> = {
  panel: { display: 'flex', flexDirection: 'column', padding: '8px 12px', gap: 8, borderBottom: '1px solid #EDEBE9' },
  messages: {
    maxHeight: 140,
    overflowY: 'auto',
    display: 'flex',
    flexDirection: 'column',
    gap: 4,
    fontSize: 12,
    color: '#323130',
  },
  row: { display: 'flex', gap: 6, alignItems: 'flex-end', flexShrink: 0 },
  textarea: {
    flex: 1,
    resize: 'none',
    border: '1px solid #8A8886',
    borderRadius: 2,
    padding: '6px 8px',
    fontSize: 13,
    fontFamily: 'inherit',
    lineHeight: 1.4,
  },
  sendBtn: {
    padding: '6px 14px',
    background: '#0078D4',
    color: '#fff',
    border: 'none',
    borderRadius: 2,
    cursor: 'pointer',
    fontSize: 13,
    alignSelf: 'flex-end',
    whiteSpace: 'nowrap',
  },
  cancelBtn: {
    padding: '6px 10px',
    background: '#D83B01',
    color: '#fff',
    border: 'none',
    borderRadius: 2,
    cursor: 'pointer',
    fontSize: 12,
    alignSelf: 'flex-end',
  },
  headers: { display: 'flex', alignItems: 'center', gap: 8, fontSize: 12, flexShrink: 0 },
  controls: { display: 'flex', alignItems: 'center', gap: 10, fontSize: 12, flexShrink: 0, flexWrap: 'wrap' },
  queue: {
    fontSize: 12,
    color: '#5C2E16',
    background: '#FFF4CE',
    border: '1px solid #F2D98C',
    borderRadius: 2,
    padding: '4px 8px',
    flexShrink: 0,
  },
  narration: {
    minHeight: 20,
    maxHeight: 160,
    overflowY: 'auto',
    color: '#605E5C',
    fontSize: 12,
    fontStyle: 'italic',
    whiteSpace: 'pre-wrap',
  },
};

export function ChatPanel({ actions, theme = light }: { actions: ChatActions; theme?: ThemeTokens }) {
  const [prompt, setPrompt] = useState('');
  const [hasHeaders, setHasHeaders] = useState(true);
  const {
    busy, activeRunId, messages, narration, addMessage, setError, resetRun,
    selectedPresetId, mode, enabledSkillIds, queuePosition, setQueuePosition,
  } = useStore();

  const handleSend = async () => {
    if (!prompt.trim() || busy) return;
    resetRun();

    let selection;
    try {
      selection = await actions.captureSelection();
    } catch (e) {
      setError('Could not read selection — select a range first.');
      return;
    }

    // Multi-turn (Option A): send the prior user/assistant turns so the agent can continue an
    // exchange (e.g. it asked a clarifying question last send). Captured before the new user turn
    // is appended so the current prompt isn't duplicated into the history.
    const history = useStore
      .getState()
      .messages.filter((m) => m.type === 'user' || m.type === 'assistant')
      .map((m) => ({ role: m.type as 'user' | 'assistant', content: m.text }));

    const payload = {
      prompt: prompt.trim(),
      selection: { ...selection, hasHeaders },
      history,
      // Phase 5: route the chosen preset/mode/skills with the request.
      presetId: selectedPresetId ?? undefined,
      mode,
      enabledSkillIds,
    };

    try {
      addMessage({ type: 'user', text: prompt.trim() });
      setPrompt('');
      const res = await actions.postChat(payload);
      // Phase 5 (D69): a queued run surfaces its position instead of a hard reject.
      if (res.queued && (res.position ?? 0) > 0) {
        setQueuePosition(res.position ?? 1);
      } else {
        setQueuePosition(null);
      }
    } catch (e: unknown) {
      const err = e as { code?: string; message?: string };
      if (err?.code === 'LLM_UNREACHABLE') {
        setError('AI reasoning unavailable — check your connection. Local data is untouched.');
      } else if (err?.code === 'CONFIG') {
        setError(err?.message ?? 'Model not configured — set an API key in Settings.');
      } else {
        setError(err?.message ?? 'Request failed');
      }
    }
  };

  const handleCancel = async () => {
    if (!activeRunId) return;
    try {
      await actions.cancelRun(activeRunId);
    } catch {
      // ignore — run may have already finished
    }
  };

  const handleKey = (e: React.KeyboardEvent<HTMLTextAreaElement>) => {
    if (e.key === 'Enter' && !e.shiftKey) {
      e.preventDefault();
      handleSend();
    }
  };

  return (
    <div style={{ ...styles.panel, borderBottomColor: theme.border, color: theme.text }}>
      {messages.length > 0 && (
        <div style={{ ...styles.messages, color: theme.text }} aria-live="polite" data-testid="chat-messages">
          {messages.map((m) => (
            <div
              key={m.id}
              style={{
                color: m.type === 'user' ? theme.accent : m.type === 'status' ? theme.textMuted : theme.text,
                fontWeight: m.type === 'status' ? 500 : 600,
                opacity: m.type === 'status' ? 0.9 : 1,
                lineHeight: 1.45,
              }}
            >
              {m.text}
            </div>
          ))}
        </div>
      )}
      {narration && (
        <div
          style={{ ...styles.narration, color: theme.name === 'dark' ? '#D2D0CE' : theme.textMuted, fontWeight: 500 }}
          data-testid="chat-narration"
        >
          {narration}
        </div>
      )}
      {queuePosition != null && queuePosition > 0 && (
        <div style={styles.queue} data-testid="queue-indicator" role="status">
          Agent busy — queued (position {queuePosition})
        </div>
      )}
      <div style={styles.controls}>
        <ModelSwitcher theme={theme} />
        <ModeToggle theme={theme} />
      </div>
      <div style={styles.headers}>
        <label>
          <input
            type="checkbox"
            checked={hasHeaders}
            onChange={(e) => setHasHeaders(e.target.checked)}
          />{' '}
          Selection has headers
        </label>
      </div>
      <div style={styles.row}>
        <textarea
          style={{
            ...styles.textarea,
            background: theme.name === 'dark' ? theme.surfaceAlt : '#fff',
            borderColor: theme.name === 'dark' ? theme.border : '#8A8886',
            color: theme.text,
            caretColor: theme.text,
            opacity: busy ? 0.6 : 1,
          }}
          rows={2}
          placeholder={busy ? 'Running…' : 'Ask about the selected range…'}
          value={prompt}
          onChange={(e) => setPrompt(e.target.value)}
          onKeyDown={handleKey}
          disabled={busy}
          aria-label="Prompt"
          data-testid="prompt-input"
        />
        {busy ? (
          <button style={styles.cancelBtn} onClick={handleCancel} aria-label="Cancel run">
            Cancel
          </button>
        ) : (
          <button
            style={{ ...styles.sendBtn, opacity: !prompt.trim() ? 0.5 : 1 }}
            onClick={handleSend}
            disabled={!prompt.trim()}
            aria-label="Send"
          >
            Send
          </button>
        )}
      </div>
    </div>
  );
}
