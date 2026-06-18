import React from 'react';
import { render, screen, fireEvent, waitFor } from '@testing-library/react';
import { TieOutCard } from '../taskpane/TieOutCard';
import { useStore } from '../store/useStore';
import type { Proposal, SourceFile, TieOutResult } from '../types';

jest.mock('../api/client');
jest.mock('../office/excel');
import * as client from '../api/client';
import * as excel from '../office/excel';

const mockPostTieOut = client.postTieOut as jest.MockedFunction<typeof client.postTieOut>;
const mockCaptureWp = excel.captureWpTotal as jest.MockedFunction<typeof excel.captureWpTotal>;

const RESULT: TieOutResult = {
  arithmeticTiesOut: true, ledgerTotal: '47250.00', bankTotal: '47250.00',
  explained: '0.00', unexplained: '0.00', wpStatus: 'verified', wpTotal: '47250.00',
  unexplainedAboveMateriality: false, materialityStatus: 'configured',
};

function file(id: string, kind: SourceFile['kind']): SourceFile {
  return { id, fileName: `${id}.csv`, filePath: `C:/eng/${id}.csv`, kind, isStale: false, schemaColumns: [] };
}
const PROPOSAL: Proposal = {
  proposalId: 'p1', runId: 'run-1', action: 'update_cell',
  target: { workbook: 'WP.xlsx', sheet: 'Recon', cell: 'D1' }, valueKind: 'value',
  oldValue: '1', newValue: '2', reasoning: 'x', citations: [],
};

beforeEach(() => {
  jest.clearAllMocks();
  mockPostTieOut.mockResolvedValue(RESULT);
  useStore.getState().resetRun();
  useStore.getState().setSourceFiles([file('ledger', 'ledger'), file('bank', 'bank')]);
  useStore.getState().setProposals([PROPOSAL]);
});

describe('TieOutCard — result rendering', () => {
  it('shows green tie + verified wp', () => {
    useStore.getState().setTieOut(RESULT);
    render(<TieOutCard />);
    expect(screen.getByText(/0.00 ✓/)).toBeInTheDocument();
    expect(screen.getByTestId('wp-status').textContent).toContain('verified');
  });

  it('shows red above-materiality flag', () => {
    useStore.getState().setTieOut({ ...RESULT, arithmeticTiesOut: false, unexplained: '-100.00', unexplainedAboveMateriality: true });
    render(<TieOutCard />);
    expect(screen.getByTestId('materiality-flag').textContent).toContain('ABOVE MATERIALITY');
  });

  it('shows unverified notice', () => {
    useStore.getState().setTieOut({ ...RESULT, wpStatus: 'unverified', wpTotal: null });
    render(<TieOutCard />);
    expect(screen.getByTestId('wp-status').textContent).toContain('unverified');
  });
});

describe('TieOutCard — run flow', () => {
  it('captures wp total when a cell ref is provided', async () => {
    mockCaptureWp.mockResolvedValue('47250.00');
    render(<TieOutCard />);
    fireEvent.click(screen.getByTestId('run-tieout'));
    fireEvent.change(screen.getByTestId('wp-cell-input'), { target: { value: 'D120' } });
    fireEvent.click(screen.getByTestId('tieout-run'));

    await waitFor(() => {
      expect(mockCaptureWp).toHaveBeenCalledWith('D120');
      expect(mockPostTieOut).toHaveBeenCalledWith(expect.objectContaining({
        runId: 'run-1', ledgerFileId: 'ledger', bankFileId: 'bank', wpTotal: '47250.00',
      }));
    });
  });

  it('sends null wp total when skipped', async () => {
    render(<TieOutCard />);
    fireEvent.click(screen.getByTestId('run-tieout'));
    fireEvent.click(screen.getByTestId('tieout-skip'));

    await waitFor(() => {
      expect(mockCaptureWp).not.toHaveBeenCalled();
      expect(mockPostTieOut).toHaveBeenCalledWith(expect.objectContaining({ wpTotal: null }));
    });
  });
});
