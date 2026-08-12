// Phase 6 (§4.1, §4.4, D71): the diff card's *presentation* moved to @auditorcopilot/shared and is
// rendered identically in the hub. This add-in wrapper keeps the surface-specific approve path —
// Excel.run write (Office.js) → /commit + audit row → status — wired into the shared card's callbacks.
import React from 'react';
import type { CardStatus, Proposal } from '../types';
import { DiffCard as SharedDiffCard } from '@auditorcopilot/shared';
import { approveWrite, jumpTo } from '../office/excel';
import { postCommit } from '../api/client';
import { useStore } from '../store/useStore';

interface Props {
  proposal: Proposal;
  status: CardStatus;
}

export function DiffCard({ proposal, status }: Props) {
  const setCardStatus = useStore((st) => st.setCardStatus);

  const handleApprove = async () => {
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
    setCardStatus(proposal.proposalId, 'rejected');
    await postCommit({ proposalId: proposal.proposalId, decision: 'rejected', runId: proposal.runId });
  };

  const handleJump = async () => {
    await jumpTo(proposal.target);
  };

  return (
    <SharedDiffCard
      proposal={proposal}
      status={status}
      onApprove={handleApprove}
      onReject={handleReject}
      onJump={handleJump}
    />
  );
}
