// Phase 6 (§4.5, D78). Hub-only file manager: browse the machine via the IPC file picker (the hub's
// reach beyond the open workbook, §5.2), add source docs via POST /api/files (the existing Phase 2
// registry / Phase 4 indexer), and show gray/yellow/green index-status dots. No new backend file API.
import React, { useState } from 'react';
import { useStore, registerFile, dark } from '@auditorcopilot/shared';
import type { FileKind, IndexStatus } from '@auditorcopilot/shared';

// Color = meaning (§6.2.1): gray unindexed/queued, yellow in-progress, green ready, red failed.
function dotColor(status: IndexStatus | null | undefined): string {
  switch (status) {
    case 'ready': return dark.ok;
    case 'parsing': case 'embedding': case 'queued': return dark.warn;
    case 'failed': return dark.bad;
    default: return dark.textMuted;
  }
}

function guessKind(path: string): FileKind {
  const p = path.toLowerCase();
  if (p.endsWith('.pdf') || p.endsWith('.docx')) return 'document';
  if (p.includes('ledger')) return 'ledger';
  if (p.includes('bank')) return 'bank';
  if (p.includes('invoice')) return 'invoice';
  return 'other';
}

export function FileManager() {
  const sourceFiles = useStore((s) => s.sourceFiles);
  const upsert = useStore((s) => s.upsertSourceFile);
  const [error, setError] = useState<string | null>(null);

  const addFiles = async () => {
    setError(null);
    const hub = (window as Window & { acHub?: { pickFiles: () => Promise<string[]> } }).acHub;
    if (!hub) { setError('File picker unavailable'); return; }
    const paths = await hub.pickFiles();
    for (const p of paths) {
      try {
        const f = await registerFile(p, guessKind(p));
        upsert(f);
      } catch (e) {
        setError((e as Error).message);
      }
    }
  };

  return (
    <div style={{ padding: '8px 12px', borderBottom: `1px solid ${dark.border}` }} data-testid="file-manager">
      <div style={{ display: 'flex', justifyContent: 'space-between', alignItems: 'center', marginBottom: 6 }}>
        <strong style={{ fontSize: 12 }}>Files</strong>
        <button onClick={addFiles} data-testid="add-file" style={{ fontSize: 11, background: 'none', border: `1px solid ${dark.border}`, color: dark.accent, borderRadius: 2, padding: '2px 8px', cursor: 'pointer' }}>+ Add</button>
      </div>
      {sourceFiles.length === 0 && <div style={{ fontSize: 11, color: dark.textMuted }}>No files yet.</div>}
      {sourceFiles.map((f) => (
        <div key={f.id} data-testid={`file-${f.id}`} style={{ display: 'flex', alignItems: 'center', gap: 6, padding: '2px 0', fontSize: 12 }}>
          <span
            data-testid={`file-dot-${f.id}`}
            data-status={f.indexStatus ?? 'unindexed'}
            style={{ width: 8, height: 8, borderRadius: '50%', background: dotColor(f.indexStatus), display: 'inline-block', flexShrink: 0 }}
            aria-hidden="true"
          />
          <span style={{ overflow: 'hidden', textOverflow: 'ellipsis', whiteSpace: 'nowrap' }} title={f.filePath}>{f.fileName}</span>
        </div>
      ))}
      {error && <div style={{ color: dark.warn, fontSize: 11, marginTop: 4 }}>{error}</div>}
    </div>
  );
}
