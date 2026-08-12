import { create } from 'zustand';
import type { Answer, CardStatus, Engagement, IndexStatus, KeyStatus, ModelPreset, Proposal, RunMode, SkillMeta, SourceFile, TieOutResult, TokenUsage } from '../types';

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
  // Phase 4
  answer: Answer | null;
  // Phase 5
  presets: ModelPreset[];
  selectedPresetId: string | null;
  mode: RunMode;
  skills: SkillMeta[];
  enabledSkillIds: string[];
  keyStatus: KeyStatus[];
  queuePosition: number | null; // >0 = queued at that position; 0/null = running/idle
  // Phase 6 (§4.6): hub-only engagement state (additive; the add-in never sets these).
  engagements: Engagement[];
  activeEngagementId: string | null;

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
  // Phase 4
  setAnswer: (answer: Answer | null) => void;
  setIndexStatus: (fileId: string, status: IndexStatus) => void;
  // Phase 5
  setPresets: (presets: ModelPreset[], defaultPresetId: string) => void;
  setSelectedPresetId: (id: string) => void;
  setMode: (mode: RunMode) => void;
  setSkills: (skills: SkillMeta[]) => void;
  toggleSkill: (id: string) => void;
  setKeyStatus: (status: KeyStatus[]) => void;
  setQueuePosition: (position: number | null) => void;
  // Phase 6
  setEngagements: (engagements: Engagement[], activeId: string | null) => void;
  setActiveEngagementId: (id: string | null) => void;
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
  answer: null,
  presets: [],
  selectedPresetId: null,
  mode: 'agent',
  skills: [],
  enabledSkillIds: [],
  keyStatus: [],
  queuePosition: null,
  engagements: [],
  activeEngagementId: null,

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
      const existing = s.sourceFiles.find((f) => f.id === file.id || f.filePath === file.filePath);
      // Preserve any live indexStatus already advanced by setIndexStatus — the HTTP/SignalR
      // registration response always carries "queued" and can arrive after the background
      // indexer has already emitted "parsing/embedding/ready" via a separate SignalR message.
      const toInsert = existing != null ? { ...file, indexStatus: existing.indexStatus } : file;
      const others = s.sourceFiles.filter((f) => f.id !== file.id && f.filePath !== file.filePath);
      return { sourceFiles: [...others, toInsert] };
    }),
  removeSourceFile: (id) => set((s) => ({ sourceFiles: s.sourceFiles.filter((f) => f.id !== id) })),
  setTieOut: (result) => set({ tieOut: result }),
  setBulkProgress: (p) => set({ bulkProgress: p }),
  setAnswer: (answer) => set({ answer }),
  setIndexStatus: (fileId, status) =>
    set((s) => ({
      sourceFiles: s.sourceFiles.map((f) => (f.id === fileId ? { ...f, indexStatus: status } : f)),
    })),
  setPresets: (presets, defaultPresetId) =>
    set((s) => ({
      presets,
      // Keep the user's pick if it still exists; otherwise default.
      selectedPresetId:
        s.selectedPresetId && presets.some((p) => p.id === s.selectedPresetId)
          ? s.selectedPresetId
          : defaultPresetId,
    })),
  setSelectedPresetId: (id) => set({ selectedPresetId: id }),
  setMode: (mode) => set({ mode }),
  setSkills: (skills) =>
    set((s) => ({
      skills,
      // Drop enabled ids that no longer exist (e.g. a skill was deleted).
      enabledSkillIds: s.enabledSkillIds.filter((id) => skills.some((sk) => sk.id === id)),
    })),
  toggleSkill: (id) =>
    set((s) => ({
      enabledSkillIds: s.enabledSkillIds.includes(id)
        ? s.enabledSkillIds.filter((x) => x !== id)
        : [...s.enabledSkillIds, id],
    })),
  setKeyStatus: (status) => set({ keyStatus: status }),
  setQueuePosition: (position) => set({ queuePosition: position }),
  setEngagements: (engagements, activeId) => set({ engagements, activeEngagementId: activeId }),
  setActiveEngagementId: (id) => set({ activeEngagementId: id }),
  resetRun: () => set({ narration: '', proposals: [], cardStatuses: {}, lastError: null, tokenUsage: null, tieOut: null, bulkProgress: null, answer: null, queuePosition: null }),
}));
