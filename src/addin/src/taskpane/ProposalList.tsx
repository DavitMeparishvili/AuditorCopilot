// Phase 6 (§4.1, §4.3, D71): the list presentation moved to @auditorcopilot/shared (<DiffCardList>).
// This add-in wrapper keeps the surface-specific Excel-write approve path (per-card + bulk) wired into
// the shared list's callbacks. Bulk approve stays a client-side sequential loop (D27) that stops on the
// first stale proposal. The hub renders the same <DiffCardList> with commit-only callbacks (§4.4).
import React from 'react';
import { DiffCardList } from '@auditorcopilot/shared';
import { useStore } from '../store/useStore';
import { approveWrite, jumpTo } from '../office/excel';
import { postCommit } from '../api/client';
import type { Proposal } from '../types';

export function ProposalList() {
  const { setCardStatus, setBulkProgress } = useStore();

  const handleApprove = async (p: Proposal) => {
    setCardStatus(p.proposalId, 'busy');
    try {
      const result = await approveWrite(p);
      if (result.stale) {
        setCardStatus(p.proposalId, 'stale');
        await postCommit({ proposalId: p.proposalId, decision: 'stale', runId: p.runId });
      } else {
        setCardStatus(p.proposalId, 'approved');
        await postCommit({ proposalId: p.proposalId, decision: 'approved', writtenValue: result.written, runId: p.runId });
      }
    } catch {
      setCardStatus(p.proposalId, 'pending');
    }
  };

  const handleReject = async (p: Proposal) => {
    setCardStatus(p.proposalId, 'rejected');
    await postCommit({ proposalId: p.proposalId, decision: 'rejected', runId: p.runId });
  };

  // Bulk approve — client-side sequential loop (D27). Stops on the first stale proposal so the stale
  // value is never written and the auditor can re-investigate (§4.9).
  const handleBulkApprove = async (pending: Proposal[]) => {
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
        await postCommit({ proposalId: p.proposalId, decision: 'approved', writtenValue: result.written, runId: p.runId });
        done += 1;
        setBulkProgress({ done, total });
      } catch {
        setCardStatus(p.proposalId, 'pending');
        break;
      }
    }
    setBulkProgress(null);
  };

  const handleBulkReject = async (pending: Proposal[]) => {
    for (const p of pending) {
      setCardStatus(p.proposalId, 'rejected');
      await postCommit({ proposalId: p.proposalId, decision: 'rejected', runId: p.runId });
    }
  };

  return (
    <DiffCardList
      onApprove={handleApprove}
      onReject={handleReject}
      onJump={(p) => jumpTo(p.target)}
      onBulkApprove={handleBulkApprove}
      onBulkReject={handleBulkReject}
    />
  );
}
