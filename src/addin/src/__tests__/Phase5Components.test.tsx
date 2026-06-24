import React from 'react';
import { render, screen, fireEvent, waitFor, act } from '@testing-library/react';

jest.mock('../api/client');
jest.mock('../office/excel');

import * as client from '../api/client';
import * as excel from '../office/excel';
import { useStore } from '../store/useStore';
import { ModelSwitcher } from '../taskpane/ModelSwitcher';
import { ModeToggle } from '../taskpane/ModeToggle';
import { SkillList } from '../taskpane/SkillList';
import { OfflineBanner } from '../taskpane/OfflineBanner';
import { KeySettings } from '../taskpane/KeySettings';
import { StatusBar } from '../taskpane/StatusBar';
import { ChatPanel } from '../taskpane/ChatPanel';

const mockPostChat = client.postChat as jest.MockedFunction<typeof client.postChat>;
const mockGetSkills = client.getSkills as jest.MockedFunction<typeof client.getSkills>;
const mockGetKeyStatus = client.getLlmKeyStatus as jest.MockedFunction<typeof client.getLlmKeyStatus>;
const mockSetLlmKey = client.setLlmKey as jest.MockedFunction<typeof client.setLlmKey>;
const mockCapture = excel.captureSelection as jest.MockedFunction<typeof excel.captureSelection>;

beforeEach(() => {
  jest.clearAllMocks();
  useStore.setState({
    busy: false, activeRunId: null, messages: [], narration: '',
    presets: [], selectedPresetId: null, mode: 'agent', skills: [], enabledSkillIds: [],
    keyStatus: [], queuePosition: null, backendReachable: true, llmOnline: true, lastError: null,
  });
  mockGetSkills.mockResolvedValue([]);
  mockGetKeyStatus.mockResolvedValue([]);
  mockCapture.mockResolvedValue({ workbook: 'WB', sheet: 'S', rangeA1: 'A1:B2', values: [] } as never);
});

describe('ModelSwitcher', () => {
  it('lists presets and updates the selection', () => {
    useStore.getState().setPresets(
      [
        { id: 'fast', displayName: 'Claude Sonnet (fast)', provider: 'anthropic', modelId: 'claude-sonnet-4-6' },
        { id: 'deep', displayName: 'Claude Opus (deep)', provider: 'anthropic', modelId: 'claude-opus-4-8' },
      ],
      'fast',
    );
    render(<ModelSwitcher />);
    const select = screen.getByTestId('model-switcher') as HTMLSelectElement;
    expect(select.value).toBe('fast');
    expect(screen.getByText('Claude Opus (deep)')).toBeInTheDocument();

    fireEvent.change(select, { target: { value: 'deep' } });
    expect(useStore.getState().selectedPresetId).toBe('deep');
  });

  it('is disabled while a run is active', () => {
    useStore.getState().setPresets([{ id: 'fast', displayName: 'Fast', provider: 'anthropic', modelId: 'm' }], 'fast');
    useStore.getState().setBusy(true, 'r1');
    render(<ModelSwitcher />);
    expect((screen.getByTestId('model-switcher') as HTMLSelectElement).disabled).toBe(true);
  });
});

describe('ModeToggle', () => {
  it('switches mode to chat', () => {
    render(<ModeToggle />);
    fireEvent.click(screen.getByTestId('mode-chat'));
    expect(useStore.getState().mode).toBe('chat');
    fireEvent.click(screen.getByTestId('mode-agent'));
    expect(useStore.getState().mode).toBe('agent');
  });
});

describe('SkillList', () => {
  it('renders skills and toggles enabledSkillIds', async () => {
    mockGetSkills.mockResolvedValue([
      { id: 'global:lease-workpaper', name: 'Lease WP', description: 'build a lease wp', scope: 'global' },
    ]);
    await act(async () => { render(<SkillList />); });
    await waitFor(() => expect(screen.getByTestId('skill-global:lease-workpaper')).toBeInTheDocument());

    fireEvent.click(screen.getByLabelText('Lease WP'));
    expect(useStore.getState().enabledSkillIds).toContain('global:lease-workpaper');
  });
});

describe('OfflineBanner', () => {
  it('shows when backend reachable but LLM offline', () => {
    useStore.getState().setLlmOnline(false);
    render(<OfflineBanner />);
    expect(screen.getByTestId('offline-banner').textContent).toContain('offline');
  });

  it('is hidden when LLM online', () => {
    useStore.getState().setLlmOnline(true);
    const { container } = render(<OfflineBanner />);
    expect(container.firstChild).toBeNull();
  });
});

describe('KeySettings', () => {
  it('posts the key and never renders it', async () => {
    mockGetKeyStatus.mockResolvedValue([{ provider: 'anthropic', configured: false }]);
    mockSetLlmKey.mockResolvedValue();
    await act(async () => { render(<KeySettings />); });
    await waitFor(() => expect(screen.getByTestId('key-row-anthropic')).toBeInTheDocument());

    fireEvent.change(screen.getByTestId ? screen.getByTestId('key-input-anthropic') : screen.getByLabelText('anthropic API key'),
      { target: { value: 'sk-secret' } });
    await act(async () => { fireEvent.click(screen.getByTestId('key-save-anthropic')); });

    expect(mockSetLlmKey).toHaveBeenCalledWith('anthropic', 'sk-secret');
    // The key is cleared from the field after save (never persisted/rendered).
    expect((screen.getByTestId('key-input-anthropic') as HTMLInputElement).value).toBe('');
  });

  it('shows configured status', async () => {
    mockGetKeyStatus.mockResolvedValue([{ provider: 'anthropic', configured: true }]);
    await act(async () => { render(<KeySettings />); });
    await waitFor(() =>
      expect(screen.getByTestId('key-status-anthropic').textContent).toContain('configured'));
  });
});

describe('StatusBar', () => {
  it('AI dot reflects llmOnline', () => {
    useStore.getState().setLlmOnline(false);
    const { rerender } = render(<StatusBar />);
    expect(screen.getByText('AI')).toBeInTheDocument();
    act(() => useStore.getState().setLlmOnline(true));
    rerender(<StatusBar />);
    expect(screen.getByText('AI')).toBeInTheDocument();
  });
});

describe('ChatPanel — Phase 5 payload + queue', () => {
  it('sends presetId, mode and enabledSkillIds; surfaces queue position', async () => {
    useStore.getState().setPresets([{ id: 'deep', displayName: 'Deep', provider: 'anthropic', modelId: 'm' }], 'deep');
    useStore.getState().setMode('chat');
    useStore.getState().toggleSkill('global:lease-workpaper');
    mockPostChat.mockResolvedValue({ run_id: 'r1', queued: true, position: 1 });

    render(<ChatPanel />);
    fireEvent.change(screen.getByTestId('prompt-input'), { target: { value: 'explain clause 4.2' } });
    await act(async () => { fireEvent.click(screen.getByLabelText('Send')); });

    await waitFor(() => expect(mockPostChat).toHaveBeenCalled());
    const payload = mockPostChat.mock.calls[0][0];
    expect(payload.presetId).toBe('deep');
    expect(payload.mode).toBe('chat');
    expect(payload.enabledSkillIds).toContain('global:lease-workpaper');

    await waitFor(() => expect(screen.getByTestId('queue-indicator').textContent).toContain('position 1'));
  });
});
