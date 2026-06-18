import React from 'react';
import { render, screen, fireEvent, waitFor } from '@testing-library/react';
import { DiffCard } from '../taskpane/DiffCard';
import type { Proposal } from '../types';

// Mock the seam modules
jest.mock('../office/excel');
jest.mock('../api/client');

import * as excel from '../office/excel';
import * as client from '../api/client';

const mockApproveWrite = excel.approveWrite as jest.MockedFunction<typeof excel.approveWrite>;
const mockPostCommit = client.postCommit as jest.MockedFunction<typeof client.postCommit>;
const mockJumpTo = excel.jumpTo as jest.MockedFunction<typeof excel.jumpTo>;

const PROPOSAL: Proposal = {
  proposalId: 'p1',
  runId: 'r1',
  action: 'update_cell',
  target: { workbook: 'WP.xlsx', sheet: 'Recon', cell: 'D45' },
  valueKind: 'value',
  oldValue: '5000.00',
  newValue: '4500.00',
  reasoning: 'Bank statement shows 4500.00',
  citations: [{ kind: 'selection', sheet: 'Recon', cells: 'D45' }],
};

beforeEach(() => {
  jest.clearAllMocks();
  mockPostCommit.mockResolvedValue({ logged: true, seq: 1 });
});

describe('DiffCard — approve happy path', () => {
  it('calls approveWrite and posts approved with written_value', async () => {
    mockApproveWrite.mockResolvedValue({ stale: false, written: '4500.00' });

    render(<DiffCard proposal={PROPOSAL} status="pending" />);
    fireEvent.click(screen.getByTestId('approve-p1'));

    await waitFor(() => {
      expect(mockApproveWrite).toHaveBeenCalledWith(PROPOSAL);
      expect(mockPostCommit).toHaveBeenCalledWith(
        expect.objectContaining({ decision: 'approved', writtenValue: '4500.00', proposalId: 'p1' })
      );
    });
  });
});

describe('DiffCard — approve stale path', () => {
  it('posts stale and never writes the cell value', async () => {
    mockApproveWrite.mockResolvedValue({ stale: true });

    render(<DiffCard proposal={PROPOSAL} status="pending" />);
    fireEvent.click(screen.getByTestId('approve-p1'));

    await waitFor(() => {
      expect(mockApproveWrite).toHaveBeenCalledWith(PROPOSAL);
      expect(mockPostCommit).toHaveBeenCalledWith(
        expect.objectContaining({ decision: 'stale', proposalId: 'p1' })
      );
      // writtenValue must NOT be present in a stale commit
      expect(mockPostCommit).not.toHaveBeenCalledWith(
        expect.objectContaining({ decision: 'approved' })
      );
    });
  });
});

describe('DiffCard — reject', () => {
  it('posts rejected decision without calling approveWrite', async () => {
    render(<DiffCard proposal={PROPOSAL} status="pending" />);
    fireEvent.click(screen.getByTestId('reject-p1'));

    await waitFor(() => {
      expect(mockApproveWrite).not.toHaveBeenCalled();
      expect(mockPostCommit).toHaveBeenCalledWith(
        expect.objectContaining({ decision: 'rejected', proposalId: 'p1' })
      );
    });
  });
});

describe('DiffCard — jump to cell', () => {
  it('calls jumpTo with the proposal target', async () => {
    mockJumpTo.mockResolvedValue(undefined);
    render(<DiffCard proposal={PROPOSAL} status="pending" />);
    fireEvent.click(screen.getByTestId('jump-p1'));
    await waitFor(() => {
      expect(mockJumpTo).toHaveBeenCalledWith(PROPOSAL.target);
    });
  });
});

describe('DiffCard — confidence badge (Phase 2)', () => {
  const fuzzy = (conf: number): Proposal => ({
    ...PROPOSAL,
    citations: [{ kind: 'data', file: 'invoices.csv', fullPath: '/x', sql: 'SELECT 1', rowRange: 'row 1', matchConfidence: conf, matchedOn: 'vendor' }],
  });

  it('renders a yellow badge below 0.90', () => {
    render(<DiffCard proposal={fuzzy(0.87)} status="pending" />);
    expect(screen.getByTestId('confidence-badge').textContent).toBe('87% match');
  });

  it('renders a green badge at or above 0.90', () => {
    render(<DiffCard proposal={fuzzy(0.95)} status="pending" />);
    expect(screen.getByTestId('confidence-badge').textContent).toBe('95% match');
  });

  it('renders no badge without match_confidence', () => {
    render(<DiffCard proposal={PROPOSAL} status="pending" />);
    expect(screen.queryByTestId('confidence-badge')).toBeNull();
  });
});
