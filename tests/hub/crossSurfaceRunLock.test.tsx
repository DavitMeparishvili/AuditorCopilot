// Phase 6 (§4.4, §16.1, D75, T-632). Cross-surface run-lock is observation, not new code: a run in one
// surface enqueues the other via the backend-central queue (P5:D69) over SignalR; the hub renders
// queueStatus as a position indicator. Approvals are lock-exempt — an approve while a run streams
// succeeds. SignalR + commit are mocked; no new backend lock code is exercised.
import React from 'react';
import { render, act, waitFor, fireEvent } from '@testing-library/react';
import type { SignalRHandlers } from '../../src/shared/state/signalr';
import type { Proposal } from '../../src/shared/types';

let captured: SignalRHandlers = {};
const postCommitMock = jest.fn(async () => ({ logged: true, seq: 1 }));

jest.mock('@auditorcopilot/shared', () => {
  const actual = jest.requireActual('@auditorcopilot/shared');
  return {
    ...actual,
    getHealth: jest.fn(async () => ({ status: 'ok', llm: 'online', auditChain: 'verified', version: '1' })),
    listFiles: jest.fn(async () => []),
    getModels: jest.fn(async () => ({ presets: [], defaultPresetId: '' })),
    getSkills: jest.fn(async () => []),
    getLlmKeyStatus: jest.fn(async () => []),
    getEngagements: jest.fn(async () => ({ active: 'default', engagements: [] })),
    postCommit: postCommitMock,
    connectSignalR: jest.fn(async (handlers: SignalRHandlers) => { captured = handlers; return { stop: () => {} }; }),
  };
});

import App from '../../src/hub/renderer/App';
import { RightPane } from '../../src/hub/renderer/layout/RightPane';
import { useStore } from '../../src/shared/state/store';

const PROPOSAL: Proposal = {
  proposalId: 'p1', runId: 'rB', action: 'update_cell',
  target: { workbook: 'WP', sheet: 'Recon', cell: 'D45' }, valueKind: 'value',
  oldValue: '5000', newValue: '4500', reasoning: 'bank shows 4500', citations: [],
};

beforeEach(() => {
  captured = {};
  postCommitMock.mockClear();
  useStore.setState({ sourceFiles: [], proposals: [], cardStatuses: {}, queuePosition: null, busy: false });
  (window as unknown as { acHub: unknown }).acHub = { readBackendInfo: async () => ({ port: 47811, token: 'tok' }) };
});

it('a queueStatus event from surface A renders "queued (position 1)" in the hub', async () => {
  render(<App />);
  await waitFor(() => expect(captured.onQueueStatus).toBeDefined());

  act(() => { captured.onQueueStatus!('rHub', 1); });
  await waitFor(() => {
    const q = document.querySelector('[data-testid="queue-indicator"]');
    expect(q?.textContent).toContain('position 1');
  });

  // Release drains → position 0 clears the indicator.
  act(() => { captured.onQueueStatus!('rHub', 0); });
  await waitFor(() => expect(document.querySelector('[data-testid="queue-indicator"]')).toBeNull());
});

it('keeps hub approval Excel-only so an unwritten value is never logged as approved', async () => {
  useStore.setState({ busy: true, activeRunId: 'rA', proposals: [PROPOSAL], cardStatuses: {} });
  const { getByTestId } = render(<RightPane />);

  const approve = getByTestId('approve-p1') as HTMLButtonElement;
  expect(approve.disabled).toBe(true);
  expect(approve.textContent).toContain('Approve in Excel');
  expect(approve.title).toContain('stale-check');
  fireEvent.click(approve);
  expect(postCommitMock).not.toHaveBeenCalled();
  expect(useStore.getState().cardStatuses['p1']).toBeUndefined();
});
