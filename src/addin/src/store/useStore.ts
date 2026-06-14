import { create } from 'zustand';
import type { CardStatus, Proposal, TokenUsage } from '../types';

export interface StatusMessage {
  id: string;
  type: 'user' | 'status' | 'narration' | 'error';
  text: string;
}

interface AppState {
  backendReachable: boolean;
  llmOnline: boolean;
  busy: boolean;
  activeRunId: string | null;
  narration: string;
  messages: StatusMessage[];
  proposals: Proposal[];
  cardStatuses: Record<string, CardStatus>;
  lastError: string | null;
  tokenUsage: TokenUsage | null;

  setBackendReachable: (v: boolean) => void;
  setLlmOnline: (v: boolean) => void;
  setBusy: (busy: boolean, runId: string | null) => void;
  appendNarration: (delta: string) => void;
  addMessage: (msg: Omit<StatusMessage, 'id'>) => void;
  setProposals: (proposals: Proposal[]) => void;
  setCardStatus: (proposalId: string, status: CardStatus) => void;
  setError: (error: string | null) => void;
  setTokenUsage: (usage: TokenUsage | null) => void;
  resetRun: () => void;
}

let _seq = 0;

export const useStore = create<AppState>((set) => ({
  backendReachable: false,
  llmOnline: false,
  busy: false,
  activeRunId: null,
  narration: '',
  messages: [],
  proposals: [],
  cardStatuses: {},
  lastError: null,
  tokenUsage: null,

  setBackendReachable: (v) => set({ backendReachable: v }),
  setLlmOnline: (v) => set({ llmOnline: v }),
  setBusy: (busy, runId) => set({ busy, activeRunId: runId }),
  appendNarration: (delta) => set((s) => ({ narration: s.narration + delta })),
  addMessage: (msg) =>
    set((s) => ({
      messages: [...s.messages, { ...msg, id: String(++_seq) }],
    })),
  setProposals: (proposals) => set({ proposals, cardStatuses: {} }),
  setCardStatus: (proposalId, status) =>
    set((s) => ({ cardStatuses: { ...s.cardStatuses, [proposalId]: status } })),
  setError: (error) => set({ lastError: error }),
  setTokenUsage: (usage) => set({ tokenUsage: usage }),
  resetRun: () => set({ narration: '', proposals: [], cardStatuses: {}, lastError: null, tokenUsage: null }),
}));
