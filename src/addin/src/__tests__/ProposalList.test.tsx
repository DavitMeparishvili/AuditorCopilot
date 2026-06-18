import React from 'react';
import { render, screen, fireEvent, waitFor } from '@testing-library/react';
import { ProposalList } from '../taskpane/ProposalList';
import { useStore } from '../store/useStore';
import type { Proposal } from '../types';

jest.mock('../office/excel');
jest.mock('../api/client');

import * as excel from '../office/excel';
import * as client from '../api/client';

const mockApproveWrite = excel.approveWrite as jest.MockedFunction<typeof excel.approveWrite>;
const mockPostCommit = client.postCommit as jest.MockedFunction<typeof client.postCommit>;

function proposal(id: string): Proposal {
  return {
    proposalId: id,
    runId: 'r1',
    action: 'update_cell',
    target: { workbook: 'WP.xlsx', sheet: 'Recon', cell: `D${id}` },
    valueKind: 'value',
    oldValue: '100',
    newValue: '200',
    reasoning: 'x',
    citations: [{ kind: 'selection', sheet: 'Recon', cells: 'D1' }],
  };
}

beforeEach(() => {
  jest.clearAllMocks();
  mockPostCommit.mockResolvedValue({ logged: true, seq: 1 });
  useStore.getState().resetRun();
  useStore.getState().setProposals([proposal('1'), proposal('2'), proposal('3'), proposal('4'), proposal('5')]);
});

describe('ProposalList — bulk approve', () => {
  it('approves all pending proposals sequentially in order', async () => {
    mockApproveWrite.mockResolvedValue({ stale: false, written: '200' });
    render(<ProposalList />);
    fireEvent.click(screen.getByTestId('bulk-approve'));

    await waitFor(() => expect(mockApproveWrite).toHaveBeenCalledTimes(5));
    const order = mockApproveWrite.mock.calls.map((c) => c[0].proposalId);
    expect(order).toEqual(['1', '2', '3', '4', '5']);
    expect(mockPostCommit).toHaveBeenCalledTimes(5);
  });

  it('stops at the first stale proposal and does not attempt the rest', async () => {
    mockApproveWrite.mockImplementation(async (p: Proposal) =>
      p.proposalId === '3' ? { stale: true } : { stale: false, written: '200' }
    );
    render(<ProposalList />);
    fireEvent.click(screen.getByTestId('bulk-approve'));

    await waitFor(() => {
      expect(mockApproveWrite).toHaveBeenCalledTimes(3); // 1, 2, 3 — then stop
    });
    const statuses = useStore.getState().cardStatuses;
    expect(statuses['3']).toBe('stale');
    expect(statuses['4']).toBeUndefined(); // never attempted
    expect(statuses['5']).toBeUndefined();
    // a stale commit was logged, but NOT an approved one for proposal 3
    expect(mockPostCommit).toHaveBeenCalledWith(expect.objectContaining({ proposalId: '3', decision: 'stale' }));
  });
});

describe('ProposalList — bulk reject', () => {
  it('rejects all without calling approveWrite', async () => {
    render(<ProposalList />);
    fireEvent.click(screen.getByTestId('bulk-reject'));

    await waitFor(() => expect(mockPostCommit).toHaveBeenCalledTimes(5));
    expect(mockApproveWrite).not.toHaveBeenCalled();
    expect(mockPostCommit.mock.calls.every((c) => c[0].decision === 'rejected')).toBe(true);
  });
});
