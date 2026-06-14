import React from 'react';
import { useStore } from '../store/useStore';
import { DiffCard } from './DiffCard';
import { approveWrite, jumpTo } from '../office/excel';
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
  empty: { color: '#605E5C', fontSize: 12, fontStyle: 'italic', textAlign: 'center', marginTop: 20 },
  usage: { fontSize: 11, color: '#605E5C', padding: '4px 0', borderTop: '1px solid #EDEBE9', marginTop: 8 },
};

export function ProposalList() {
  const { proposals, cardStatuses, setCardStatus, tokenUsage } = useStore();

  const pendingCount = proposals.filter((p) => (cardStatuses[p.proposalId] ?? 'pending') === 'pending').length;

  const handleBulkApprove = async () => {
    for (const p of proposals) {
      const status = cardStatuses[p.proposalId] ?? 'pending';
      if (status !== 'pending') continue;
      setCardStatus(p.proposalId, 'busy');
      try {
        const result = await approveWrite(p);
        if (result.stale) {
          setCardStatus(p.proposalId, 'stale');
          await postCommit({ proposalId: p.proposalId, decision: 'stale', runId: p.runId });
        } else {
          setCardStatus(p.proposalId, 'approved');
          await postCommit({
            proposalId: p.proposalId,
            decision: 'approved',
            writtenValue: result.written,
            runId: p.runId,
          });
        }
      } catch {
        setCardStatus(p.proposalId, 'pending');
      }
    }
  };

  if (proposals.length === 0) return null;

  return (
    <div style={styles.container}>
      <div style={styles.header}>
        <span style={styles.title}>{proposals.length} proposal{proposals.length !== 1 ? 's' : ''}</span>
        {pendingCount > 1 && (
          <button style={styles.bulkBtn} onClick={handleBulkApprove} data-testid="bulk-approve">
            Approve all ({pendingCount})
          </button>
        )}
      </div>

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
