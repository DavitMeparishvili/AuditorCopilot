// Phase 6 (§4.5, T-643). The audit-log viewer renders rows WITH and WITHOUT the Phase 5 fields
// (skill_ids/skill_hash/run_mode/model_used) — old + new chains — and never crashes on a null field.
import React from 'react';
import { render, waitFor } from '@testing-library/react';
import { AuditLogViewer } from '../../src/hub/renderer/panels/AuditLogViewer';
import type { AuditLogEntry } from '../../src/shared/types';

const newRow: AuditLogEntry = {
  seq: 2, tsUtc: '2026-06-25T10:00:00Z', runId: 'r2', entryType: 'decision',
  proposalId: 'p1', action: 'update_cell', status: 'approved', oldValue: '5000', newValue: '4500',
  modelUsed: 'anthropic/claude-sonnet-4-6', skillIds: 'global:lease-workpaper', skillHash: 'abc123', runMode: 'agent',
};

// A pre-Phase-5 row: all the Phase 5 fields are null/absent.
const oldRow: AuditLogEntry = {
  seq: 1, tsUtc: '2026-01-01T10:00:00Z', runId: 'r1', entryType: 'generation',
  proposalId: null, action: null, status: null, oldValue: null, newValue: null,
  modelUsed: null, skillIds: null, skillHash: null, runMode: null,
};

it('renders new + old rows without crashing on null Phase-5 fields', async () => {
  const loadLog = jest.fn(async () => ({ entries: [newRow, oldRow], chainVerified: true }));
  const { getByTestId } = render(<AuditLogViewer loadLog={loadLog} />);

  await waitFor(() => {
    expect(getByTestId('audit-row-2')).not.toBeNull();
    expect(getByTestId('audit-row-1')).not.toBeNull();
  });

  // New-row Phase 5 fields render; old-row nulls render as a placeholder, not a crash.
  expect(getByTestId('audit-row-2').textContent).toContain('agent');
  expect(getByTestId('audit-row-2').textContent).toContain('global:lease-workpaper');
  expect(getByTestId('audit-row-1').textContent).toContain('—');
  expect(getByTestId('chain-status').textContent).toContain('verified');
});

it('tolerates a broken chain flag and an empty log', async () => {
  const { getByTestId, queryByTestId } = render(
    <AuditLogViewer loadLog={jest.fn(async () => ({ entries: [], chainVerified: false }))} />,
  );
  await waitFor(() => expect(getByTestId('chain-status').textContent).toContain('BROKEN'));
  expect(queryByTestId('audit-row-1')).toBeNull();
});
