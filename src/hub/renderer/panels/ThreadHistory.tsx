// Phase 6 (§4.5, D78). Hub-only threads/history: past + active agent runs, each resumable into the
// middle pane. v1 derives the list from the session's run records (the messages/proposals already in the
// shared store carry run ids); a fuller resumable-run store is Release 2. No new backend API.
import React from 'react';
import { useStore, dark } from '@auditorcopilot/shared';

export interface Thread {
  runId: string;
  title: string;
  active: boolean;
}

export function ThreadHistory({ onSelect }: { onSelect?: (runId: string) => void }) {
  const { activeRunId, proposals, messages } = useStore();

  // Derive distinct threads from the current session: the active run + any run that produced proposals.
  const ids = new Set<string>();
  if (activeRunId) ids.add(activeRunId);
  proposals.forEach((p) => ids.add(p.runId));
  const firstUser = messages.find((m) => m.type === 'user')?.text;

  const threads: Thread[] = [...ids].map((runId) => ({
    runId,
    title: runId === activeRunId && firstUser ? firstUser : `Run ${runId.slice(0, 8)}`,
    active: runId === activeRunId,
  }));

  return (
    <div style={{ padding: '8px 12px', borderBottom: `1px solid ${dark.border}` }} data-testid="thread-history">
      <strong style={{ fontSize: 12, display: 'block', marginBottom: 6 }}>Threads</strong>
      {threads.length === 0 && <div style={{ fontSize: 11, color: dark.textMuted }}>No runs yet.</div>}
      {threads.map((t) => (
        <button
          key={t.runId}
          data-testid={`thread-${t.runId}`}
          onClick={() => onSelect?.(t.runId)}
          style={{
            display: 'block', width: '100%', textAlign: 'left', background: t.active ? dark.surfaceAlt : 'none',
            border: 'none', color: dark.text, padding: '3px 4px', fontSize: 12, cursor: 'pointer', borderRadius: 2,
            overflow: 'hidden', textOverflow: 'ellipsis', whiteSpace: 'nowrap',
          }}
        >
          {t.active ? '● ' : '○ '}{t.title}
        </button>
      ))}
    </div>
  );
}
