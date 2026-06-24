import React from 'react';
import { useStore } from '../store/useStore';

const style: React.CSSProperties = {
  padding: '6px 12px',
  background: '#FED9CC',
  color: '#5C2E16',
  fontSize: 12,
  borderBottom: '1px solid #F1BFA8',
  flexShrink: 0,
};

/**
 * Phase 5 (§4.11): shown when the proactive health probe reports the LLM offline (D6A). Local search,
 * DuckDB queries, and RAG retrieval keep working — only the AI reasoning turn is blocked.
 */
export function OfflineBanner() {
  const { llmOnline, backendReachable } = useStore();
  // Only meaningful when the backend itself is reachable (otherwise the StatusBar tells the real story).
  if (!backendReachable || llmOnline) return null;
  return (
    <div style={style} role="status" data-testid="offline-banner">
      AI reasoning unavailable — offline. Local search and queries still work.
    </div>
  );
}
