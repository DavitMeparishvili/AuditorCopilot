import React, { useState } from 'react';
import type { CardStatus, Citation, Proposal } from '../types';
import { approveWrite, jumpTo } from '../office/excel';
import { postCommit } from '../api/client';
import { useStore } from '../store/useStore';

interface Props {
  proposal: Proposal;
  status: CardStatus;
}

const s: Record<string, React.CSSProperties> = {
  card: {
    border: '1px solid #EDEBE9',
    borderRadius: 4,
    padding: 12,
    marginBottom: 8,
    background: '#fff',
  },
  header: { display: 'flex', justifyContent: 'space-between', alignItems: 'flex-start', marginBottom: 6 },
  cell: { fontWeight: 600, fontSize: 12, color: '#0078D4' },
  diffRow: { display: 'flex', gap: 12, fontSize: 12, marginBottom: 6 },
  old: { flex: 1, padding: 4, background: '#FDE7E9', borderRadius: 2, textDecoration: 'line-through', color: '#A4262C' },
  arrow: { alignSelf: 'center', color: '#605E5C' },
  new: { flex: 1, padding: 4, background: '#DFF6DD', borderRadius: 2, color: '#107C10', fontWeight: 600 },
  delta: { fontSize: 11, color: '#605E5C', marginBottom: 6 },
  reasoning: { fontSize: 12, color: '#323130', marginBottom: 6, lineHeight: 1.4 },
  citationToggle: {
    fontSize: 11,
    color: '#0078D4',
    cursor: 'pointer',
    background: 'none',
    border: 'none',
    padding: 0,
    textDecoration: 'underline',
    marginBottom: 4,
  },
  citation: {
    fontSize: 11,
    color: '#605E5C',
    background: '#F3F2F1',
    padding: '4px 8px',
    borderRadius: 2,
    marginBottom: 4,
    wordBreak: 'break-word',
  },
  sqlPre: {
    fontFamily: 'Consolas, monospace',
    fontSize: 10,
    color: '#323130',
    whiteSpace: 'pre-wrap',
    marginTop: 4,
  },
  actions: { display: 'flex', gap: 6, marginTop: 8, flexWrap: 'wrap' },
  approveBtn: { padding: '4px 12px', fontSize: 12, border: 'none', borderRadius: 2, cursor: 'pointer', background: '#107C10', color: '#fff' },
  rejectBtn: { padding: '4px 12px', fontSize: 12, border: 'none', borderRadius: 2, cursor: 'pointer', background: '#D83B01', color: '#fff' },
  jumpBtn: { padding: '4px 12px', fontSize: 12, border: 'none', borderRadius: 2, cursor: 'pointer', background: '#0078D4', color: '#fff' },
  staleMsg: { fontSize: 11, color: '#E8A200', marginTop: 6, fontStyle: 'italic' },
  badgeGreen: { fontSize: 10, padding: '2px 6px', borderRadius: 10, background: '#DFF6DD', color: '#107C10', marginLeft: 6 },
  badgeYellow: { fontSize: 10, padding: '2px 6px', borderRadius: 10, background: '#FFF4CE', color: '#8A6D00', marginLeft: 6 },
};

/** Phase 2 (§4.9): confidence badge — green ≥ 0.90, yellow below. */
function ConfidenceBadge({ proposal }: { proposal: Proposal }) {
  const conf = proposal.citations
    .map((c) => (c.kind === 'data' ? c.matchConfidence : undefined))
    .find((v): v is number => typeof v === 'number');
  if (conf == null) return null;
  const pct = Math.round(conf * 100);
  return (
    <span style={conf >= 0.9 ? s.badgeGreen : s.badgeYellow} data-testid="confidence-badge">
      {pct}% match
    </span>
  );
}

function badgeStyle(status: CardStatus): React.CSSProperties {
  return {
    fontSize: 10,
    padding: '2px 6px',
    borderRadius: 10,
    background:
      status === 'approved' ? '#DFF6DD' :
      status === 'rejected' ? '#FDE7E9' :
      status === 'stale'    ? '#FFF4CE' :
      status === 'busy'     ? '#EDEBE9' : '#EFF6FC',
    color:
      status === 'approved' ? '#107C10' :
      status === 'rejected' ? '#D83B01' :
      status === 'stale'    ? '#E8A200' :
      status === 'busy'     ? '#605E5C' : '#0078D4',
  };
}

function CitationView({ citation }: { citation: Citation }) {
  if (citation.kind === 'selection') {
    return (
      <div style={s.citation}>
        Selection: {citation.sheet}!{citation.cells}
      </div>
    );
  }
  return (
    <div style={s.citation}>
      <strong>{citation.file}</strong> ({citation.rowRange})
      {citation.sql && <pre style={s.sqlPre}>{citation.sql}</pre>}
    </div>
  );
}

function computeDelta(oldVal: string, newVal: string): string {
  const o = parseFloat(oldVal);
  const n = parseFloat(newVal);
  if (isNaN(o) || isNaN(n)) return '';
  const delta = n - o;
  return `Δ ${delta >= 0 ? '+' : ''}${delta.toFixed(2)}`;
}

export function DiffCard({ proposal, status }: Props) {
  const [showCitations, setShowCitations] = useState(false);
  const setCardStatus = useStore((st) => st.setCardStatus);

  // Show action buttons while pending or busy; hide once a terminal decision is reached
  const isDone = status === 'approved' || status === 'rejected' || status === 'stale';
  const isBusy = status === 'busy';

  const handleApprove = async () => {
    if (isDone || isBusy) return;
    setCardStatus(proposal.proposalId, 'busy');
    try {
      const result = await approveWrite(proposal);
      if (result.stale) {
        setCardStatus(proposal.proposalId, 'stale');
        await postCommit({ proposalId: proposal.proposalId, decision: 'stale', runId: proposal.runId });
      } else {
        setCardStatus(proposal.proposalId, 'approved');
        await postCommit({
          proposalId: proposal.proposalId,
          decision: 'approved',
          writtenValue: result.written,
          runId: proposal.runId,
        });
      }
    } catch {
      setCardStatus(proposal.proposalId, 'pending');
    }
  };

  const handleReject = async () => {
    if (isDone || isBusy) return;
    setCardStatus(proposal.proposalId, 'rejected');
    await postCommit({ proposalId: proposal.proposalId, decision: 'rejected', runId: proposal.runId });
  };

  const handleJump = async () => {
    await jumpTo(proposal.target);
  };

  return (
    <div style={s.card} data-testid={`diff-card-${proposal.proposalId}`}>
      <div style={s.header}>
        <span style={s.cell}>
          {proposal.target.sheet}!{proposal.target.cell}
          <ConfidenceBadge proposal={proposal} />
        </span>
        <span style={badgeStyle(status)}>{status}</span>
      </div>

      <div style={s.diffRow}>
        <span style={s.old}>{proposal.oldValue}</span>
        <span style={s.arrow}>→</span>
        <span style={s.new}>{proposal.newValue}</span>
      </div>

      {computeDelta(proposal.oldValue, proposal.newValue) && (
        <div style={s.delta}>{computeDelta(proposal.oldValue, proposal.newValue)}</div>
      )}

      <div style={s.reasoning}>{proposal.reasoning}</div>

      <button
        style={s.citationToggle}
        onClick={() => setShowCitations((v) => !v)}
        aria-expanded={showCitations}
      >
        {showCitations ? 'Hide citations' : `Show citations (${proposal.citations.length})`}
      </button>

      {showCitations && proposal.citations.map((c, i) => (
        <CitationView key={i} citation={c} />
      ))}

      {status === 'stale' && (
        <div style={s.staleMsg}>Stale — source cell changed before write.</div>
      )}

      {!isDone && (
        <div style={s.actions}>
          <button
            style={{ ...s.approveBtn, opacity: isBusy ? 0.5 : 1 }}
            onClick={handleApprove}
            disabled={isBusy}
            data-testid={`approve-${proposal.proposalId}`}
          >
            Approve
          </button>
          <button
            style={{ ...s.rejectBtn, opacity: isBusy ? 0.5 : 1 }}
            onClick={handleReject}
            disabled={isBusy}
            data-testid={`reject-${proposal.proposalId}`}
          >
            Reject
          </button>
          <button
            style={s.jumpBtn}
            onClick={handleJump}
            data-testid={`jump-${proposal.proposalId}`}
          >
            Jump to cell
          </button>
        </div>
      )}
    </div>
  );
}
