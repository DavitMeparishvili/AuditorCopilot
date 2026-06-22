import React, { useEffect, useState } from 'react';
import { getBindings, putBindings } from '../api/client';
import { useStore } from '../store/useStore';
import type { BindingSource, DataSourceBinding, SourceFile, TemplateBindingField, TemplateBindingSet } from '../types';

// ── Styles ────────────────────────────────────────────────────────────────────

const s: Record<string, React.CSSProperties> = {
  container: { padding: '8px 12px', borderBottom: '1px solid #EDEBE9' },
  title: { fontSize: 13, fontWeight: 600, color: '#323130', marginBottom: 6 },
  subtitle: { fontSize: 11, color: '#605E5C', marginBottom: 8 },
  fieldRow: { display: 'flex', alignItems: 'center', gap: 6, padding: '3px 0', flexWrap: 'wrap' },
  fieldName: { minWidth: 140, fontSize: 12, fontWeight: 500, color: '#323130' },
  select: { fontSize: 12, padding: '2px 4px' },
  refInput: { fontSize: 12, padding: '2px 6px', width: 140 },
  offsetInput: { fontSize: 12, padding: '2px 6px', width: 60 },
  actions: { display: 'flex', gap: 8, marginTop: 10 },
  saveBtn: { fontSize: 12, padding: '4px 12px', background: '#0078D4', color: '#fff', border: 'none', borderRadius: 2, cursor: 'pointer' },
  saveBtnDisabled: { fontSize: 12, padding: '4px 12px', background: '#C8C6C4', color: '#fff', border: 'none', borderRadius: 2, cursor: 'not-allowed' },
  err: { color: '#A4262C', fontSize: 11, marginTop: 4 },
  ok: { color: '#107C10', fontSize: 11, marginTop: 4 },
  loading: { color: '#605E5C', fontSize: 11 },
  section: { marginTop: 10, paddingTop: 8, borderTop: '1px solid #EDEBE9' },
  sectionTitle: { fontSize: 12, fontWeight: 600, color: '#323130', marginBottom: 4 },
  sectionSubtitle: { fontSize: 11, color: '#605E5C', marginBottom: 6 },
  dsRow: { display: 'flex', alignItems: 'center', gap: 6, marginBottom: 4, flexWrap: 'wrap' },
  dsLabel: { minWidth: 60, fontSize: 12, color: '#323130' },
  filterInput: { fontSize: 12, padding: '2px 6px', flex: 1, minWidth: 160 },
};

const SOURCE_LABELS: Record<BindingSource, string> = {
  unbound: '— select source —',
  column:  'From column',
  const:   'Constant',
  today:   'Date today ± N',
  ask:     'Ask me',
};

const FORMAT_OPTIONS = [
  { value: '',         label: 'raw (no formatting)' },
  { value: 'currency', label: 'Currency ($#,##0.00)' },
  { value: 'date',     label: 'Date (Month D, YYYY)' },
];

// ── Component ─────────────────────────────────────────────────────────────────

interface Props {
  /** The template file whose bindings to configure. */
  file: SourceFile;
  /** Columns available from the bound data file (for column dropdown). */
  dataFileColumns?: string[];
  /** Called after a successful save. */
  onSaved?: () => void;
}

export function TemplateParametersPanel({ file, dataFileColumns = [], onSaved }: Props) {
  const { sourceFiles } = useStore();
  const dataFiles = sourceFiles.filter((f) => f.kind !== 'template' && f.id !== file.id);

  const [bindings, setBindings] = useState<TemplateBindingSet | null>(null);
  const [loading, setLoading] = useState(true);
  const [saving, setSaving] = useState(false);
  const [err, setErr] = useState<string | null>(null);
  const [saved, setSaved] = useState(false);

  // Load bindings on mount.
  useEffect(() => {
    let cancelled = false;
    setLoading(true);
    setErr(null);
    getBindings(file.id)
      .then((b) => {
        if (cancelled) return;
        // Merge stored bindings with the live placeholder list from file.schemaColumns.
        // Fields present in the template but absent from the stored binding set appear as Unbound
        // so the user can configure them — prevents the panel hiding unconfigured placeholders.
        const storedByName = new Map(b.fields.map((f) => [f.name, f]));
        const liveNames = file.schemaColumns.map((c) => c.name);
        const mergedFields = liveNames.length > 0
          ? liveNames.map((name) => storedByName.get(name) ?? { name, source: 'unbound' as BindingSource })
          : b.fields;
        setBindings({ ...b, fields: mergedFields });
        setLoading(false);
      })
      .catch((e) => { if (!cancelled) { setErr((e as Error).message); setLoading(false); } });
    return () => { cancelled = true; };
  }, [file.id]);

  const hasColumnBindings = bindings?.fields.some((f) => f.source === 'column') ?? false;
  const allBound = (bindings?.fields.every((f) => f.source !== 'unbound') ?? false)
    && (!hasColumnBindings || !!bindings?.dataSource?.fileId);

  const updateField = (idx: number, patch: Partial<TemplateBindingField>) => {
    if (!bindings) return;
    const fields = bindings.fields.map((f, i) => (i === idx ? { ...f, ...patch } : f));
    setBindings({ ...bindings, fields });
    setSaved(false);
  };

  const updateDataSource = (patch: Partial<DataSourceBinding> | null) => {
    if (!bindings) return;
    const dataSource = patch === null ? null : { ...(bindings.dataSource ?? { fileId: '' }), ...patch };
    setBindings({ ...bindings, dataSource });
    setSaved(false);
  };

  const handleSave = async () => {
    if (!bindings || !allBound) return;
    setSaving(true);
    setErr(null);
    setSaved(false);
    try {
      await putBindings(file.id, bindings);
      setSaved(true);
      onSaved?.();
    } catch (e) {
      setErr((e as Error).message ?? 'Could not save bindings');
    } finally {
      setSaving(false);
    }
  };

  if (loading) return <div style={s.container}><span style={s.loading}>Loading bindings…</span></div>;

  return (
    <div style={s.container} data-testid="template-params-panel">
      <div style={s.title}>Template Parameters — {file.fileName}</div>
      <div style={s.subtitle}>Configure the source for each placeholder. All fields must be bound before generating.</div>

      {bindings?.fields.map((field, idx) => (
        <div key={field.name} style={s.fieldRow} data-testid={`field-row-${field.name}`}>
          <span style={s.fieldName}>{field.name}</span>

          <select
            style={s.select}
            value={field.source}
            onChange={(e) => updateField(idx, { source: e.target.value as BindingSource, ref: null, value: null })}
            data-testid={`source-${field.name}`}
          >
            {(Object.keys(SOURCE_LABELS) as BindingSource[]).map((k) => (
              <option key={k} value={k}>{SOURCE_LABELS[k]}</option>
            ))}
          </select>

          {field.source === 'column' && (
            dataFileColumns.length > 0 ? (
              <select
                style={s.select}
                value={field.ref ?? ''}
                onChange={(e) => updateField(idx, { ref: e.target.value || null })}
                data-testid={`col-${field.name}`}
              >
                <option value="">— column —</option>
                {dataFileColumns.map((c) => <option key={c} value={c}>{c}</option>)}
              </select>
            ) : (
              <input
                style={s.refInput}
                placeholder="column name"
                value={field.ref ?? ''}
                onChange={(e) => updateField(idx, { ref: e.target.value || null })}
                data-testid={`col-input-${field.name}`}
              />
            )
          )}

          {field.source === 'column' && (
            <select
              style={s.select}
              value={field.format ?? ''}
              onChange={(e) => updateField(idx, { format: e.target.value || null })}
              data-testid={`format-${field.name}`}
            >
              {FORMAT_OPTIONS.map((o) => <option key={o.value} value={o.value}>{o.label}</option>)}
            </select>
          )}

          {field.source === 'const' && (
            <input
              style={s.refInput}
              placeholder="constant value"
              value={field.value ?? ''}
              onChange={(e) => updateField(idx, { value: e.target.value || null })}
              data-testid={`const-${field.name}`}
            />
          )}

          {field.source === 'today' && (
            <input
              style={s.offsetInput}
              type="number"
              placeholder="±days"
              value={field.offsetDays ?? ''}
              onChange={(e) => updateField(idx, { offsetDays: e.target.value ? parseInt(e.target.value, 10) : null })}
              data-testid={`offset-${field.name}`}
            />
          )}

          {field.source === 'ask' && (
            <input
              style={s.refInput}
              placeholder="prompt text (optional)"
              value={field.askPrompt ?? ''}
              onChange={(e) => updateField(idx, { askPrompt: e.target.value || null })}
              data-testid={`ask-prompt-${field.name}`}
            />
          )}
        </div>
      ))}

      {hasColumnBindings && (
        <div style={s.section} data-testid="datasource-section">
          <div style={s.sectionTitle}>Data Source</div>
          <div style={s.sectionSubtitle}>
            Required when using column bindings — the file whose rows are passed to the resolver.
          </div>
          <div style={s.dsRow}>
            <span style={s.dsLabel}>File</span>
            <select
              style={s.select}
              value={bindings?.dataSource?.fileId ?? ''}
              onChange={(e) => {
                const val = e.target.value;
                updateDataSource(val ? { fileId: val } : null);
              }}
              data-testid="ds-file-select"
            >
              <option value="">— none —</option>
              {dataFiles.map((f) => (
                <option key={f.id} value={f.id}>{f.fileName} [{f.kind}]</option>
              ))}
            </select>
          </div>
          {bindings?.dataSource?.fileId && (
            <div style={s.dsRow}>
              <span style={s.dsLabel}>Filter</span>
              <input
                style={s.filterInput}
                placeholder="e.g. normalize_amount(CAST(balance AS VARCHAR)) > :materiality"
                value={bindings.dataSource.filter ?? ''}
                onChange={(e) => updateDataSource({ filter: e.target.value || null })}
                data-testid="ds-filter-input"
              />
            </div>
          )}
          {hasColumnBindings && !bindings?.dataSource?.fileId && (
            <div style={s.err} data-testid="ds-required-warning">
              A data source file is required when using column bindings.
            </div>
          )}
        </div>
      )}

      <div style={s.actions}>
        <button
          style={allBound ? s.saveBtn : s.saveBtnDisabled}
          disabled={!allBound || saving}
          onClick={handleSave}
          data-testid="save-bindings"
        >
          {saving ? 'Saving…' : 'Save Bindings'}
        </button>
      </div>

      {!allBound && (
        <div style={s.err} data-testid="unbound-warning">
          {bindings?.fields.some((f) => f.source === 'unbound')
            ? 'All fields must have a source before generating letters.'
            : 'A data source file must be selected when using column bindings.'}
        </div>
      )}
      {err && <div style={s.err} data-testid="bindings-error">{err}</div>}
      {saved && <div style={s.ok} data-testid="bindings-saved">Bindings saved.</div>}
    </div>
  );
}
