import React from 'react';
import { render, screen } from '@testing-library/react';
import App from '../taskpane/App';

jest.mock('../api/client');
jest.mock('../api/signalr', () => ({
  connectSignalR: jest.fn().mockResolvedValue({}),
}));
jest.mock('../office/excel');

import * as client from '../api/client';

const mockGetBootstrap = client.getBootstrap as jest.MockedFunction<typeof client.getBootstrap>;
const mockGetHealth = client.getHealth as jest.MockedFunction<typeof client.getHealth>;
const mockListFiles = client.listFiles as jest.MockedFunction<typeof client.listFiles>;
const mockGetModels = client.getModels as jest.MockedFunction<typeof client.getModels>;
const mockGetSkills = client.getSkills as jest.MockedFunction<typeof client.getSkills>;
const mockGetKeyStatus = client.getLlmKeyStatus as jest.MockedFunction<typeof client.getLlmKeyStatus>;

beforeEach(() => {
  jest.clearAllMocks();
  mockGetHealth.mockResolvedValue({ status: 'ok', llm: 'online', auditChain: 'verified', version: '1.0' });
  mockListFiles.mockResolvedValue([]);
  mockGetModels.mockResolvedValue({ presets: [], defaultPresetId: '' });
  mockGetSkills.mockResolvedValue([]);
  mockGetKeyStatus.mockResolvedValue([]);
});

describe('App — bootstrap missing', () => {
  it('shows error pane when __AC_BOOTSTRAP__ is absent', () => {
    mockGetBootstrap.mockImplementation(() => {
      throw new Error('AC_BOOTSTRAP_MISSING');
    });

    render(<App />);

    expect(screen.getByTestId('bootstrap-error')).toBeInTheDocument();
    expect(screen.getByText(/must be opened through the AuditorCopilot add-in/i)).toBeInTheDocument();
  });
});

describe('App — busy state', () => {
  it('prompt input is disabled when busy', async () => {
    mockGetBootstrap.mockReturnValue({ token: 'test-token', apiBase: 'https://localhost:47810' });

    const { useStore } = await import('../store/useStore');
    // Reset store to idle before rendering
    useStore.getState().resetRun();
    useStore.getState().setBusy(false, null);

    const { act } = await import('@testing-library/react');
    render(<App />);

    await act(async () => {
      useStore.getState().setBusy(true, 'run-123');
    });

    const input = screen.getByTestId('prompt-input') as HTMLTextAreaElement;
    expect(input.disabled).toBe(true);
  });
});
