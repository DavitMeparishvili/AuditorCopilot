import React from 'react';
import { useStore } from '../state/store';
import { DiffCard } from './DiffCard';
import type { Proposal } from '../types';

/**
 * Phase 6 (§4.3, §6.2.1, D71). The right-pane proposal review list — the same component the add-in's
 * task pane renders as its diff region. Presentational: the per-card and bulk side effects are injected
 * (`onApprove`/`onReject`/`onJump`/`onBulkApprove`/`onBulkReject`). The add-in injects Excel-write +
 * commit; the hub disables approval because it cannot stale-check/write (§4.4). Proposals/statuses/usage
 * come from the shared store.
 */
export interface DiffCardListProps {
  onApprove?: (proposal: Proposal) => void | Promise<void>;
  onReject?: (proposal: Proposal) => void | Promise<void>;
  onJump?: (proposal: Proposal) => void | Promise<void>;
  onBulkApprove?: (pending: Proposal[]) => void | Promise<void>;
  onBulkReject?: (pending: Proposal[]) => void | Promise<void>;
  allowApprove?: boolean;
  approveLabel?: string;
  approvalHint?: string;
}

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
  usage: { fontSize: 11, color: '#605E5C', padding: '4px 0', borderTop: '1px solid #EDEBE9', marginTop: 8 },
};

export function DiffCardList({
  onApprove,
  onReject,
  onJump,
  onBulkApprove,
  onBulkReject,
  allowApprove = true,
  approveLabel,
  approvalHint,
}: DiffCardListProps) {
  const { proposals, cardStatuses, tokenUsage, bulkProgress } = useStore();

  const pending = proposals.filter((p) => (cardStatuses[p.proposalId] ?? 'pending') === 'pending');
  const pendingCount = pending.length;

  if (proposals.length === 0) return null;

  return (
    <div style={styles.container}>
      <div style={styles.header}>
        <span style={styles.title}>{proposals.length} proposal{proposals.length !== 1 ? 's' : ''}</span>
        {pendingCount > 1 && (
          <span>
            {allowApprove && (
              <button style={styles.bulkBtn} onClick={() => onBulkApprove?.(pending)} data-testid="bulk-approve">
                Approve all ({pendingCount})
              </button>
            )}
            <button style={styles.rejectAllBtn} onClick={() => onBulkReject?.(pending)} data-testid="bulk-reject">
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
          onApprove={onApprove}
          onReject={onReject}
          onJump={onJump}
          approveDisabled={!allowApprove}
          approveLabel={approveLabel}
          approvalHint={approvalHint}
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
