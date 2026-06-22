import React, { useState } from 'react';
import { useStore } from '../store/useStore';
import { registerFile, removeFile } from '../api/client';
import { TemplateParametersPanel } from './TemplateParametersPanel';
import type { FileKind, SourceFile } from '../types';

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

const KINDS: FileKind[] = ['ledger', 'bank', 'invoice', 'template', 'other'];

export function SourceDocumentList() {
  const { sourceFiles, upsertSourceFile, removeSourceFile } = useStore();
  const [adding, setAdding] = useState(false);
  const [path, setPath] = useState('');
  const [kind, setKind] = useState<FileKind>('ledger');
  const [err, setErr] = useState<string | null>(null);
  const [configuringFile, setConfiguringFile] = useState<SourceFile | null>(null);

  const handleAdd = async () => {
    setErr(null);
    if (!path.trim()) return;
    try {
      const file = await registerFile(path.trim(), kind);
      // SignalR fileRegistered will also upsert; doing it here keeps the UI snappy.
      upsertSourceFile(file);
      setPath('');
      setAdding(false);
    } catch (e) {
      setErr((e as Error).message ?? 'Could not register file');
    }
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
          <span style={f.isStale ? s.dotStale : s.dotFresh}>●</span>
          <span style={s.name}>{f.fileName}</span>
          <span style={s.kind}>[{f.kind}]</span>
          <span style={f.isStale ? s.staleLabel : s.dotFresh} data-testid={`stale-${f.id}`}>
            {f.isStale ? '⚠ stale' : '✓ fresh'}
          </span>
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
          <button style={s.submit} onClick={handleAdd} data-testid="add-file-submit">Add</button>
        </div>
      )}

      {err && <div style={s.err} data-testid="add-file-error">{err}</div>}
    </div>
  );
}
