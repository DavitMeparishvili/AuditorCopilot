import React, { useState } from 'react';
import { useStore } from '../store/useStore';
import { registerFile, removeFile, reindexFile } from '../api/client';
import { TemplateParametersPanel } from './TemplateParametersPanel';
import type { FileKind, IndexStatus, SourceFile, Tier } from '../types';

const s: Record<string, React.CSSProperties> = {
  container: { padding: '8px 12px', borderBottom: '1px solid #EDEBE9' },
  title: { fontSize: 13, fontWeight: 600, color: '#323130', marginBottom: 6 },
  row: { display: 'flex', alignItems: 'center', gap: 6, fontSize: 12, padding: '2px 0' },
  dotFresh: { color: '#107C10' },
  dotStale: { color: '#E8A200' },
  name: { flex: 1 },
  kind: { color: '#605E5C', fontSize: 11 },
  staleLabel: { color: '#E8A200', fontSize: 11 },
  removeBtn: { background: 'none', border: 'none', color: '#A4262C', cursor: 'pointer', fontSize: 12 },
  configBtn: { background: 'none', border: 'none', color: '#0078D4', cursor: 'pointer', fontSize: 11, textDecoration: 'underline', padding: 0 },
  addBtn: { background: 'none', border: 'none', color: '#0078D4', cursor: 'pointer', fontSize: 12, padding: 0, marginTop: 4 },
  form: { display: 'flex', gap: 4, marginTop: 6, flexWrap: 'wrap' },
  input: { flex: 1, minWidth: 140, fontSize: 12, padding: '3px 6px' },
  select: { fontSize: 12 },
  submit: { fontSize: 12, padding: '3px 8px', background: '#0078D4', color: '#fff', border: 'none', borderRadius: 2, cursor: 'pointer' },
  err: { color: '#A4262C', fontSize: 11, marginTop: 4 },
};

const KINDS: FileKind[] = ['ledger', 'bank', 'invoice', 'template', 'document', 'other'];

// Phase 4 (§4.9.1): index-status dot colour + label by queue state.
const INDEX_DOT: Record<IndexStatus, { color: string; label: string }> = {
  unindexed: { color: '#A19F9D', label: 'unindexed' },
  queued: { color: '#A19F9D', label: 'queued' },
  parsing: { color: '#E8A200', label: 'parsing' },
  embedding: { color: '#E8A200', label: 'embedding' },
  ready: { color: '#107C10', label: 'ready' },
  failed: { color: '#A4262C', label: 'failed' },
  not_indexable: { color: '#A4262C', label: 'no text layer' },
};

export function SourceDocumentList() {
  const { sourceFiles, upsertSourceFile, removeSourceFile } = useStore();
  const [adding, setAdding] = useState(false);
  const [path, setPath] = useState('');
  const [kind, setKind] = useState<FileKind>('ledger');
  const [tier, setTier] = useState<Tier>('engagement');
  const [err, setErr] = useState<string | null>(null);
  const [configuringFile, setConfiguringFile] = useState<SourceFile | null>(null);

  const handleAdd = async () => {
    setErr(null);
    if (!path.trim()) return;
    try {
      const file = kind === 'document'
        ? await registerFile(path.trim(), kind, tier)
        : await registerFile(path.trim(), kind);
      // SignalR fileRegistered will also upsert; doing it here keeps the UI snappy.
      upsertSourceFile(file);
      setPath('');
      setAdding(false);
    } catch (e) {
      setErr((e as Error).message ?? 'Could not register file');
    }
  };

  const handleReindex = async (id: string) => {
    try { await reindexFile(id); } catch (e) { setErr((e as Error).message ?? 'Reindex failed'); }
  };

  const handleRemove = async (id: string, fileName: string) => {
    // eslint-disable-next-line no-alert
    if (!window.confirm(`Remove "${fileName}" from the registry? (the file on disk is untouched)`)) return;
    await removeFile(id);
    removeSourceFile(id);
  };

  return (
    <div style={s.container} data-testid="source-documents">
      <div style={s.title}>Source Documents</div>

      {sourceFiles.map((f) => (
        <div key={f.id} style={s.row} data-testid={`source-file-${f.id}`}>
          {f.kind === 'document' ? (
            <>
              <span
                style={{ color: INDEX_DOT[f.indexStatus ?? 'unindexed'].color }}
                data-testid={`index-dot-${f.id}`}
                data-status={f.indexStatus ?? 'unindexed'}
              >
                ●
              </span>
              <span style={s.name}>{f.fileName}</span>
              <span style={s.kind}>[{f.tier ?? 'engagement'}]</span>
              <span style={s.kind} data-testid={`index-status-${f.id}`}>
                {INDEX_DOT[f.indexStatus ?? 'unindexed'].label}
              </span>
              {f.indexStatus === 'failed' && (
                <button style={s.configBtn} onClick={() => handleReindex(f.id)} data-testid={`reindex-${f.id}`}>
                  Reindex
                </button>
              )}
            </>
          ) : (
            <>
              <span style={f.isStale ? s.dotStale : s.dotFresh}>●</span>
              <span style={s.name}>{f.fileName}</span>
              <span style={s.kind}>[{f.kind}]</span>
              <span style={f.isStale ? s.staleLabel : s.dotFresh} data-testid={`stale-${f.id}`}>
                {f.isStale ? '⚠ stale' : '✓ fresh'}
              </span>
            </>
          )}
          {f.kind === 'template' && (
            <button
              style={s.configBtn}
              onClick={() => setConfiguringFile(configuringFile?.id === f.id ? null : f)}
              data-testid={`configure-${f.id}`}
            >
              {configuringFile?.id === f.id ? 'Close' : 'Configure'}
            </button>
          )}
          <button style={s.removeBtn} onClick={() => handleRemove(f.id, f.fileName)} data-testid={`remove-${f.id}`}>
            ✕
          </button>
        </div>
      ))}

      {configuringFile && (
        <TemplateParametersPanel
          file={configuringFile}
          onSaved={() => setConfiguringFile(null)}
        />
      )}

      {!adding && (
        <button style={s.addBtn} onClick={() => setAdding(true)} data-testid="add-file-toggle">
          + Add file
        </button>
      )}

      {adding && (
        <div style={s.form}>
          <input
            style={s.input}
            placeholder="Full file path…"
            value={path}
            onChange={(e) => setPath(e.target.value)}
            data-testid="add-file-path"
          />
          <select
            style={s.select}
            value={kind}
            onChange={(e) => setKind(e.target.value as FileKind)}
            data-testid="add-file-kind"
          >
            {KINDS.map((k) => (
              <option key={k} value={k}>{k}</option>
            ))}
          </select>
          {kind === 'document' && (
            <select
              style={s.select}
              value={tier}
              onChange={(e) => setTier(e.target.value as Tier)}
              data-testid="add-file-tier"
            >
              <option value="engagement">engagement</option>
              <option value="global">global</option>
            </select>
          )}
          <button style={s.submit} onClick={handleAdd} data-testid="add-file-submit">Add</button>
        </div>
      )}

      {err && <div style={s.err} data-testid="add-file-error">{err}</div>}
    </div>
  );
}
