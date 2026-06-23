import React from 'react';
import { render, screen, fireEvent, waitFor, act } from '@testing-library/react';
import { SourceDocumentList } from '../taskpane/SourceDocumentList';
import { useStore } from '../store/useStore';
import type { SourceFile } from '../types';

jest.mock('../api/client');
import * as client from '../api/client';

const mockRegister = client.registerFile as jest.MockedFunction<typeof client.registerFile>;
const mockReindex = client.reindexFile as jest.MockedFunction<typeof client.reindexFile>;

function doc(id: string, indexStatus: SourceFile['indexStatus']): SourceFile {
  return {
    id, fileName: `${id}.pdf`, filePath: `C:/eng/${id}.pdf`, kind: 'document',
    tier: 'engagement', indexStatus, hasTextLayer: true, isStale: false, schemaColumns: [],
  };
}

beforeEach(() => {
  jest.clearAllMocks();
  useStore.getState().resetRun();
  useStore.getState().setSourceFiles([]);
});

describe('SourceDocumentList — documents (Phase 4)', () => {
  it('reveals the tier selector only when kind=document', () => {
    render(<SourceDocumentList />);
    fireEvent.click(screen.getByTestId('add-file-toggle'));
    expect(screen.queryByTestId('add-file-tier')).toBeNull();
    fireEvent.change(screen.getByTestId('add-file-kind'), { target: { value: 'document' } });
    expect(screen.getByTestId('add-file-tier')).toBeInTheDocument();
  });

  it('registers a global-tier document with the chosen tier', async () => {
    mockRegister.mockResolvedValue(doc('policy', 'queued'));
    render(<SourceDocumentList />);
    fireEvent.click(screen.getByTestId('add-file-toggle'));
    fireEvent.change(screen.getByTestId('add-file-path'), { target: { value: 'C:/lib/policy.pdf' } });
    fireEvent.change(screen.getByTestId('add-file-kind'), { target: { value: 'document' } });
    fireEvent.change(screen.getByTestId('add-file-tier'), { target: { value: 'global' } });
    fireEvent.click(screen.getByTestId('add-file-submit'));

    await waitFor(() =>
      expect(mockRegister).toHaveBeenCalledWith('C:/lib/policy.pdf', 'document', 'global'));
  });

  it('renders an index-status dot driven by the queue state', () => {
    useStore.getState().setSourceFiles([doc('lease', 'ready')]);
    render(<SourceDocumentList />);
    expect(screen.getByTestId('index-dot-lease').getAttribute('data-status')).toBe('ready');
    expect(screen.getByTestId('index-status-lease').textContent).toBe('ready');
  });

  it('transitions the dot when indexingStatus updates the store', () => {
    useStore.getState().setSourceFiles([doc('lease', 'queued')]);
    render(<SourceDocumentList />);
    expect(screen.getByTestId('index-dot-lease').getAttribute('data-status')).toBe('queued');
    act(() => useStore.getState().setIndexStatus('lease', 'ready'));
    expect(screen.getByTestId('index-dot-lease').getAttribute('data-status')).toBe('ready');
  });

  it('offers a reindex action on a failed document and calls the API', async () => {
    mockReindex.mockResolvedValue(undefined);
    useStore.getState().setSourceFiles([doc('lease', 'failed')]);
    render(<SourceDocumentList />);
    fireEvent.click(screen.getByTestId('reindex-lease'));
    await waitFor(() => expect(mockReindex).toHaveBeenCalledWith('lease'));
  });
});
