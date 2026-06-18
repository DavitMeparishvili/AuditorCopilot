import React from 'react';
import { render, screen, fireEvent, waitFor } from '@testing-library/react';
import { SourceDocumentList } from '../taskpane/SourceDocumentList';
import { useStore } from '../store/useStore';
import type { SourceFile } from '../types';

jest.mock('../api/client');
import * as client from '../api/client';

const mockRegister = client.registerFile as jest.MockedFunction<typeof client.registerFile>;
const mockRemove = client.removeFile as jest.MockedFunction<typeof client.removeFile>;

function file(id: string, kind: SourceFile['kind'], stale = false): SourceFile {
  return { id, fileName: `${id}.csv`, filePath: `C:/eng/${id}.csv`, kind, isStale: stale, schemaColumns: [] };
}

beforeEach(() => {
  jest.clearAllMocks();
  useStore.getState().setSourceFiles([file('ledger', 'ledger'), file('bank', 'bank', true)]);
});

describe('SourceDocumentList', () => {
  it('renders registered files with stale state', () => {
    render(<SourceDocumentList />);
    expect(screen.getByText('ledger.csv')).toBeInTheDocument();
    expect(screen.getByTestId('stale-ledger').textContent).toContain('fresh');
    expect(screen.getByTestId('stale-bank').textContent).toContain('stale');
  });

  it('registers a file via the add form', async () => {
    mockRegister.mockResolvedValue(file('inv', 'invoice'));
    render(<SourceDocumentList />);
    fireEvent.click(screen.getByTestId('add-file-toggle'));
    fireEvent.change(screen.getByTestId('add-file-path'), { target: { value: 'C:/eng/inv.csv' } });
    fireEvent.change(screen.getByTestId('add-file-kind'), { target: { value: 'invoice' } });
    fireEvent.click(screen.getByTestId('add-file-submit'));

    await waitFor(() => expect(mockRegister).toHaveBeenCalledWith('C:/eng/inv.csv', 'invoice'));
  });

  it('removes a file after confirmation', async () => {
    mockRemove.mockResolvedValue();
    const confirmSpy = jest.spyOn(window, 'confirm').mockReturnValue(true);
    render(<SourceDocumentList />);
    fireEvent.click(screen.getByTestId('remove-ledger'));
    await waitFor(() => expect(mockRemove).toHaveBeenCalledWith('ledger'));
    confirmSpy.mockRestore();
  });

  it('surfaces a registration error', async () => {
    mockRegister.mockRejectedValue(new Error('Path outside engagement root.'));
    render(<SourceDocumentList />);
    fireEvent.click(screen.getByTestId('add-file-toggle'));
    fireEvent.change(screen.getByTestId('add-file-path'), { target: { value: '/etc/passwd' } });
    fireEvent.click(screen.getByTestId('add-file-submit'));
    await waitFor(() => expect(screen.getByTestId('add-file-error').textContent).toContain('outside'));
  });
});
