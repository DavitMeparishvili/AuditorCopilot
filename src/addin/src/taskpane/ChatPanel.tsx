import React, { useRef, useState } from 'react';
import { useStore } from '../store/useStore';
import { captureSelection } from '../office/excel';
import { postChat, cancelRun } from '../api/client';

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

export function ChatPanel() {
  const [prompt, setPrompt] = useState('');
  const [hasHeaders, setHasHeaders] = useState(true);
  const { busy, activeRunId, messages, narration, addMessage, setError, resetRun } = useStore();

  const handleSend = async () => {
    if (!prompt.trim() || busy) return;
    resetRun();

    let selection;
    try {
      selection = await captureSelection();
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

    const payload = { prompt: prompt.trim(), selection: { ...selection, hasHeaders }, history };

    try {
      addMessage({ type: 'user', text: prompt.trim() });
      setPrompt('');
      await postChat(payload);
    } catch (e: unknown) {
      const err = e as { code?: string; message?: string };
      if (err?.code === 'AGENT_BUSY') {
        setError('Another run is in progress. Wait for it to complete.');
      } else if (err?.code === 'LLM_UNREACHABLE') {
        setError('AI reasoning unavailable — check your connection. Local data is untouched.');
      } else {
        setError(err?.message ?? 'Request failed');
      }
    }
  };

  const handleCancel = async () => {
    if (!activeRunId) return;
    try {
      await cancelRun(activeRunId);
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
    <div style={styles.panel}>
      {messages.length > 0 && (
        <div style={styles.messages} aria-live="polite">
          {messages.map((m) => (
            <div key={m.id} style={{ opacity: m.type === 'status' ? 0.7 : 1 }}>
              {m.text}
            </div>
          ))}
        </div>
      )}
      {narration && <div style={styles.narration}>{narration}</div>}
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
