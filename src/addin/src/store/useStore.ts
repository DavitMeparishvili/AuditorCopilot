import { create } from 'zustand';
import type { CardStatus, Proposal, SourceFile, TieOutResult, TokenUsage } from '../types';

export interface StatusMessage {
  id: string;
  type: 'user' | 'assistant' | 'status' | 'narration' | 'error';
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
  // Phase 2
  sourceFiles: SourceFile[];
  tieOut: TieOutResult | null;
  bulkProgress: { done: number; total: number } | null;

  setBackendReachable: (v: boolean) => void;
  setLlmOnline: (v: boolean) => void;
  setBusy: (busy: boolean, runId: string | null) => void;
  appendNarration: (delta: string) => void;
  addMessage: (msg: Omit<StatusMessage, 'id'>) => void;
  setProposals: (proposals: Proposal[]) => void;
  setCardStatus: (proposalId: string, status: CardStatus) => void;
  setError: (error: string | null) => void;
  setTokenUsage: (usage: TokenUsage | null) => void;
  // Phase 2
  setSourceFiles: (files: SourceFile[]) => void;
  upsertSourceFile: (file: SourceFile) => void;
  removeSourceFile: (id: string) => void;
  setTieOut: (result: TieOutResult | null) => void;
  setBulkProgress: (p: { done: number; total: number } | null) => void;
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
  sourceFiles: [],
  tieOut: null,
  bulkProgress: null,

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
  setSourceFiles: (files) => set({ sourceFiles: files }),
  upsertSourceFile: (file) =>
    set((s) => {
      const others = s.sourceFiles.filter((f) => f.id !== file.id && f.filePath !== file.filePath);
      return { sourceFiles: [...others, file] };
    }),
  removeSourceFile: (id) => set((s) => ({ sourceFiles: s.sourceFiles.filter((f) => f.id !== id) })),
  setTieOut: (result) => set({ tieOut: result }),
  setBulkProgress: (p) => set({ bulkProgress: p }),
  resetRun: () => set({ narration: '', proposals: [], cardStatuses: {}, lastError: null, tokenUsage: null, tieOut: null, bulkProgress: null }),
}));
