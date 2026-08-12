// Phase 6 (§4.5, D78). Hub-only, read-only chronological audit view. Renders the Phase 5 fields
// (skill_ids/skill_hash/run_mode/model_used) and TOLERATES their absence on old rows (never crashes on
// a null Phase-5 field). Reads the existing audit API; no schema change. The fetch is injected so the
// tolerance test drives rows directly.
import React, { useEffect, useState } from 'react';
import { getAuditLog, dark } from '@auditorcopilot/shared';
import type { AuditLogEntry } from '@auditorcopilot/shared';

export interface AuditLogViewerProps {
  loadLog?: () => Promise<{ entries: AuditLogEntry[]; chainVerified: boolean }>;
}

const cell: React.CSSProperties = { padding: '4px 8px', fontSize: 11, borderBottom: `1px solid ${dark.border}`, verticalAlign: 'top' };
const head: React.CSSProperties = { ...cell, color: dark.textMuted, fontWeight: 600, position: 'sticky', top: 0, background: dark.surfaceAlt };

export function AuditLogViewer({ loadLog = () => getAuditLog(200) }: AuditLogViewerProps) {
  const [entries, setEntries] = useState<AuditLogEntry[]>([]);
  const [chainVerified, setChainVerified] = useState<boolean | null>(null);

  useEffect(() => {
    loadLog()
      .then((r) => { setEntries(r.entries); setChainVerified(r.chainVerified); })
      .catch(() => { /* backend may be down; the status bar surfaces it */ });
  }, [loadLog]);

  return (
    <div style={{ height: '100%', overflow: 'auto', color: dark.text, fontFamily: dark.mono }} data-testid="audit-log-viewer">
      <div style={{ padding: '8px 12px', display: 'flex', justifyContent: 'space-between', alignItems: 'center' }}>
        <strong style={{ fontFamily: dark.sans, fontSize: 13 }}>Audit log</strong>
        {chainVerified != null && (
          <span data-testid="chain-status" style={{ fontSize: 11, color: chainVerified ? dark.ok : dark.bad }}>
            {chainVerified ? 'chain verified ✓' : 'CHAIN BROKEN'}
          </span>
        )}
      </div>
      <table style={{ width: '100%', borderCollapse: 'collapse' }}>
        <thead>
          <tr>
            <th style={head}>seq</th>
            <th style={head}>type</th>
            <th style={head}>status</th>
            <th style={head}>old → new</th>
            <th style={head}>model</th>
            <th style={head}>mode</th>
            <th style={head}>skills</th>
          </tr>
        </thead>
        <tbody>
          {entries.map((e) => (
            <tr key={e.seq} data-testid={`audit-row-${e.seq}`}>
              <td style={cell}>{e.seq}</td>
              <td style={cell}>{e.entryType}</td>
              <td style={cell}>{e.status ?? '—'}</td>
              <td style={cell}>
                {e.oldValue != null || e.newValue != null
                  ? `${e.oldValue ?? '∅'} → ${e.newValue ?? '∅'}`
                  : '—'}
              </td>
              <td style={cell}>{e.modelUsed ?? '—'}</td>
              <td style={cell}>{e.runMode ?? '—'}</td>
              <td style={cell} title={e.skillHash ?? ''}>{e.skillIds ?? '—'}</td>
            </tr>
          ))}
        </tbody>
      </table>
      {entries.length === 0 && (
        <div style={{ padding: 16, color: dark.textMuted, fontFamily: dark.sans, fontSize: 12 }}>No audit entries yet.</div>
      )}
    </div>
  );
}
