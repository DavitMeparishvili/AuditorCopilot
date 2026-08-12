// Phase 6 (§4.3, §4.4, D70/D74). Right pane — "adjudicate the output". Mounts the SAME shared
// <DiffCardList> the add-in renders. The hub has no Office.js, so it cannot perform the mandatory
// stale-check + workbook write. Approval is therefore disabled here; the auditor must approve in Excel.
// Reject remains safe from either surface because it never mutates the workbook.
import React from 'react';
import { DiffCardList, postCommit, useStore, dark } from '@auditorcopilot/shared';
import type { Proposal } from '@auditorcopilot/shared';

export function RightPane({ onJumpToAudit }: { onJumpToAudit?: () => void }) {
  const setCardStatus = useStore((s) => s.setCardStatus);

  const reject = async (p: Proposal) => {
    setCardStatus(p.proposalId, 'rejected');
    await postCommit({ proposalId: p.proposalId, decision: 'rejected', runId: p.runId });
  };
  const bulkReject = async (pending: Proposal[]) => { for (const p of pending) await reject(p); };

  return (
    <div style={{ display: 'flex', flexDirection: 'column', height: '100%' }}>
      <div style={{ display: 'flex', justifyContent: 'space-between', alignItems: 'center', padding: '8px 12px', borderBottom: `1px solid ${dark.border}` }}>
        <span style={{ fontSize: 12, fontWeight: 600, color: dark.textMuted }}>Proposals</span>
        <button
          onClick={onJumpToAudit}
          data-testid="jump-to-audit"
          style={{ fontSize: 11, background: 'none', border: `1px solid ${dark.border}`, color: dark.accent, borderRadius: 2, padding: '2px 8px', cursor: 'pointer' }}
        >
          Audit log →
        </button>
      </div>
      <DiffCardList
        onReject={reject}
        onBulkReject={bulkReject}
        allowApprove={false}
        approveLabel="Approve in Excel"
        approvalHint="Open the target workbook in Excel to stale-check and apply this proposal safely."
      />
    </div>
  );
}
