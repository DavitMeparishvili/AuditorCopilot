// Phase 6 (§4.4, D74, T-631). Shared session: the hub and the add-in are clients of the ONE backend +
// SignalR hub, reflecting state into the SAME shared store. A backend fileIndexed/fileRegistered event
// updates both surfaces; a file added via the hub's /api/files surfaces in the add-in's list — because
// there is one session, not a sync. SignalR is mocked; both surfaces are co-mounted against it.
import React from 'react';
import { render, act, waitFor } from '@testing-library/react';
import type { SignalRHandlers } from '../../src/shared/state/signalr';
import type { SourceFile } from '../../src/shared/types';

let captured: SignalRHandlers = {};

jest.mock('@auditorcopilot/shared', () => {
  const actual = jest.requireActual('@auditorcopilot/shared');
  return {
    ...actual,
    getHealth: jest.fn(async () => ({ status: 'ok', llm: 'online', auditChain: 'verified', version: '1' })),
    listFiles: jest.fn(async () => []),
    getModels: jest.fn(async () => ({ presets: [], defaultPresetId: '' })),
    getSkills: jest.fn(async () => []),
    getLlmKeyStatus: jest.fn(async () => []),
    getEngagements: jest.fn(async () => ({ active: 'default', engagements: [{ id: 'default', name: 'ClientX', rootPath: '/x' }] })),
    registerFile: jest.fn(async (filePath: string): Promise<SourceFile> => ({
      id: 'f-ledger', fileName: 'ledger.csv', filePath, kind: 'ledger', isStale: false, schemaColumns: [], indexStatus: 'queued',
    })),
    connectSignalR: jest.fn(async (handlers: SignalRHandlers) => { captured = handlers; return { stop: () => {} }; }),
  };
});

import App from '../../src/hub/renderer/App';
import { useStore } from '../../src/shared/state/store';

// A stand-in for "the add-in's source-document list" — a second surface reading the SAME shared store.
function AddinFileList() {
  const files = useStore((s) => s.sourceFiles);
  return <ul data-testid="addin-file-list">{files.map((f) => <li key={f.id} data-testid={`addin-file-${f.id}`}>{f.fileName}</li>)}</ul>;
}

beforeEach(() => {
  captured = {};
  useStore.setState({ sourceFiles: [], proposals: [], queuePosition: null, busy: false });
  (window as unknown as { acHub: unknown }).acHub = { readBackendInfo: async () => ({ port: 47811, token: 'tok' }) };
});

it('a backend fileRegistered event updates BOTH surfaces from one shared store/SignalR client', async () => {
  render(<><App /><AddinFileList /></>);
  // Wait for the hub session to wire SignalR (captures the handlers).
  await waitFor(() => expect(captured.onFileRegistered).toBeDefined());

  const file: SourceFile = { id: 'f-ledger', fileName: 'ledger.csv', filePath: 'M:/Audits/ClientX/ledger.csv', kind: 'ledger', isStale: false, schemaColumns: [], indexStatus: 'queued' };
  act(() => { captured.onFileRegistered!(file); });

  // Hub file manager AND the co-mounted "add-in" list both show it — no re-add (§0 step 4).
  await waitFor(() => {
    expect(document.querySelector('[data-testid="file-f-ledger"]')).not.toBeNull();
    expect(document.querySelector('[data-testid="addin-file-f-ledger"]')).not.toBeNull();
  });
});

it('an index-status SignalR event drives the file dot green in the hub', async () => {
  render(<App />);
  // Register the file via SignalR (the initial mocked listFiles() returns [], so seed via the event).
  await waitFor(() => expect(captured.onFileRegistered).toBeDefined());
  const file: SourceFile = { id: 'f-ledger', fileName: 'ledger.csv', filePath: 'x', kind: 'ledger', isStale: false, schemaColumns: [], indexStatus: 'queued' };
  act(() => { captured.onFileRegistered!(file); });
  await waitFor(() => expect(document.querySelector('[data-testid="file-dot-f-ledger"]')).not.toBeNull());

  act(() => { captured.onIndexingStatus!('f-ledger', 'ready'); });
  await waitFor(() => {
    const dot = document.querySelector('[data-testid="file-dot-f-ledger"]');
    expect(dot?.getAttribute('data-status')).toBe('ready');
  });
});
