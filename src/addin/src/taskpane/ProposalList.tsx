import React from 'react';
import { useStore } from '../store/useStore';
import { DiffCard } from './DiffCard';
import { approveWrite } from '../office/excel';
import { postCommit } from '../api/client';

const styles: Record<string, React.CSSProperties> = {
  container: { flex: 1, overflowY: 'auto', padding: '8px 12px' },
  header: { display: 'flex', justifyContent: 'space-between', alignItems: 'center', marginBottom: 8 },
  title: { fontSize: 13, fontWeight: 600, color: '#323130' },
  bulkBtn: {
    padding: '4px 12px',
    background: '#107C10',
    color: '#fff',
    border: 'none',
    borderRadius: 2,
    cursor: 'pointer',
    fontSize: 12,
  },
  rejectAllBtn: {
    padding: '4px 12px',
    background: '#D83B01',
    color: '#fff',
    border: 'none',
    borderRadius: 2,
    cursor: 'pointer',
    fontSize: 12,
    marginLeft: 6,
  },
  progress: { fontSize: 11, color: '#605E5C', fontStyle: 'italic', marginBottom: 6 },
  empty: { color: '#605E5C', fontSize: 12, fontStyle: 'italic', textAlign: 'center', marginTop: 20 },
  usage: { fontSize: 11, color: '#605E5C', padding: '4px 0', borderTop: '1px solid #EDEBE9', marginTop: 8 },
};

export function ProposalList() {
  const { proposals, cardStatuses, setCardStatus, tokenUsage, bulkProgress, setBulkProgress } = useStore();

  const pending = proposals.filter((p) => (cardStatuses[p.proposalId] ?? 'pending') === 'pending');
  const pendingCount = pending.length;

  // Bulk approve — client-side sequential loop (D27). Stops on the first stale proposal so the
  // stale value is never written and the auditor can re-investigate (§4.9).
  const handleBulkApprove = async () => {
    const total = pending.length;
    let done = 0;
    setBulkProgress({ done, total });
    for (const p of pending) {
      setCardStatus(p.proposalId, 'busy');
      try {
        const result = await approveWrite(p);
        if (result.stale) {
          setCardStatus(p.proposalId, 'stale');
          await postCommit({ proposalId: p.proposalId, decision: 'stale', runId: p.runId });
          break; // stop — do not continue to remaining proposals
        }
        setCardStatus(p.proposalId, 'approved');
        await postCommit({
          proposalId: p.proposalId,
          decision: 'approved',
          writtenValue: result.written,
          runId: p.runId,
        });
        done += 1;
        setBulkProgress({ done, total });
      } catch {
        setCardStatus(p.proposalId, 'pending');
        break;
      }
    }
    setBulkProgress(null);
  };

  // Bulk reject — no Excel write; logs a rejected decision for each pending proposal.
  const handleBulkReject = async () => {
    for (const p of pending) {
      setCardStatus(p.proposalId, 'rejected');
      await postCommit({ proposalId: p.proposalId, decision: 'rejected', runId: p.runId });
    }
  };

  if (proposals.length === 0) return null;

  return (
    <div style={styles.container}>
      <div style={styles.header}>
        <span style={styles.title}>{proposals.length} proposal{proposals.length !== 1 ? 's' : ''}</span>
        {pendingCount > 1 && (
          <span>
            <button style={styles.bulkBtn} onClick={handleBulkApprove} data-testid="bulk-approve">
              Approve all ({pendingCount})
            </button>
            <button style={styles.rejectAllBtn} onClick={handleBulkReject} data-testid="bulk-reject">
              Reject all
            </button>
          </span>
        )}
      </div>

      {bulkProgress && (
        <div style={styles.progress} data-testid="bulk-progress">
          Approving {bulkProgress.done} / {bulkProgress.total}…
        </div>
      )}

      {proposals.map((p) => (
        <DiffCard
          key={p.proposalId}
          proposal={p}
          status={cardStatuses[p.proposalId] ?? 'pending'}
        />
      ))}

      {tokenUsage && (
        <div style={styles.usage}>
          Tokens: {tokenUsage.promptTokens + tokenUsage.completionTokens} · Est. cost: ${tokenUsage.estimatedCostUsd?.toFixed(4) ?? '—'}
        </div>
      )}
    </div>
  );
}
