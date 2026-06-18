import React, { useState } from 'react';
import { useStore } from '../store/useStore';
import { postTieOut } from '../api/client';
import { captureWpTotal } from '../office/excel';

const s: Record<string, React.CSSProperties> = {
  card: { border: '1px solid #EDEBE9', borderRadius: 4, padding: 12, margin: '8px 12px', background: '#fff' },
  title: { fontSize: 13, fontWeight: 600, color: '#323130', marginBottom: 8 },
  line: { display: 'flex', justifyContent: 'space-between', fontSize: 12, padding: '1px 0' },
  ties: { color: '#107C10', fontWeight: 600 },
  wpVerified: { color: '#107C10', fontSize: 12, marginTop: 6 },
  wpUnverified: { color: '#605E5C', fontStyle: 'italic', fontSize: 12, marginTop: 6 },
  wpMismatch: { color: '#E8A200', fontSize: 12, marginTop: 6 },
  materiality: { color: '#A4262C', fontWeight: 700, fontSize: 12, marginTop: 6 },
  runBtn: { marginTop: 8, padding: '4px 12px', background: '#0078D4', color: '#fff', border: 'none', borderRadius: 2, cursor: 'pointer', fontSize: 12 },
  form: { marginTop: 8, display: 'flex', gap: 4, flexWrap: 'wrap', alignItems: 'center' },
  input: { fontSize: 12, padding: '3px 6px', flex: 1, minWidth: 120 },
  smallBtn: { fontSize: 12, padding: '3px 8px', border: 'none', borderRadius: 2, cursor: 'pointer', color: '#fff' },
  err: { color: '#A4262C', fontSize: 11, marginTop: 4 },
};

export function TieOutCard() {
  const { sourceFiles, proposals, tieOut, setTieOut } = useStore();
  const [running, setRunning] = useState(false);
  const [showForm, setShowForm] = useState(false);
  const [cellRef, setCellRef] = useState('');
  const [err, setErr] = useState<string | null>(null);

  const ledger = sourceFiles.find((f) => f.kind === 'ledger');
  const bank = sourceFiles.find((f) => f.kind === 'bank');
  const runId = proposals[0]?.runId;
  const ready = !!ledger && !!bank && !!runId;

  const run = async (withCell: boolean) => {
    if (!ready) return;
    setErr(null);
    setRunning(true);
    try {
      let wpTotal: string | null = null;
      if (withCell && cellRef.trim()) {
        wpTotal = await captureWpTotal(cellRef.trim());
      }
      const result = await postTieOut({
        runId: runId!,
        ledgerFileId: ledger!.id,
        bankFileId: bank!.id,
        wpTotal,
      });
      setTieOut(result); // SignalR tieoutCompleted will also update
      setShowForm(false);
    } catch (e) {
      setErr((e as Error).message ?? 'Tie-out failed');
    } finally {
      setRunning(false);
    }
  };

  const money = (v?: string | null) => (v == null ? '—' : v);

  return (
    <div style={s.card} data-testid="tieout-card">
      <div style={s.title}>Reconciliation Tie-Out</div>

      {tieOut && (
        <>
          <div style={s.line}><span>Ledger:</span><span>{money(tieOut.ledgerTotal)}</span></div>
          <div style={s.line}><span>Bank:</span><span>{money(tieOut.bankTotal)}</span></div>
          <div style={s.line}><span>Explained:</span><span>{money(tieOut.explained)}</span></div>
          <div style={s.line}>
            <span>Unexplained:</span>
            <span style={tieOut.arithmeticTiesOut ? s.ties : undefined}>
              {money(tieOut.unexplained)}{tieOut.arithmeticTiesOut ? ' ✓' : ''}
            </span>
          </div>

          {tieOut.unexplainedAboveMateriality && (
            <div style={s.materiality} data-testid="materiality-flag">
              ⛔ Unexplained {tieOut.unexplained} ABOVE MATERIALITY
            </div>
          )}

          {tieOut.wpStatus === 'verified' && (
            <div style={s.wpVerified} data-testid="wp-status">Working paper: verified ({money(tieOut.wpTotal)})</div>
          )}
          {tieOut.wpStatus === 'unverified' && (
            <div style={s.wpUnverified} data-testid="wp-status">Working paper: unverified — Excel cell not provided</div>
          )}
          {tieOut.wpStatus === 'mismatch' && (
            <div style={s.wpMismatch} data-testid="wp-status">⚠ Working paper: mismatch</div>
          )}
        </>
      )}

      {!showForm && (
        <button style={s.runBtn} onClick={() => setShowForm(true)} disabled={!ready} data-testid="run-tieout">
          Run Tie-Out
        </button>
      )}

      {showForm && (
        <div style={s.form}>
          <input
            style={s.input}
            placeholder="Working-paper total cell (e.g. D120)"
            value={cellRef}
            onChange={(e) => setCellRef(e.target.value)}
            data-testid="wp-cell-input"
          />
          <button style={{ ...s.smallBtn, background: '#0078D4' }} onClick={() => run(true)} disabled={running} data-testid="tieout-run">
            Run
          </button>
          <button style={{ ...s.smallBtn, background: '#605E5C' }} onClick={() => run(false)} disabled={running} data-testid="tieout-skip">
            Skip
          </button>
        </div>
      )}

      {err && <div style={s.err} data-testid="tieout-error">{err}</div>}
    </div>
  );
}
