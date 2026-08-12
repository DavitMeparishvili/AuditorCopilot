// Phase 6 (§4.4, D74). The hub renderer is a CLIENT of the same backend + SignalR hub as the add-in.
// This hook reflects backend state into the SAME shared store the add-in uses (so a file indexed in the
// hub is live in the add-in, and vice versa — there is one session, not a sync). It is the hub's analogue
// of the add-in App's effect, wired to the identical shared client/signalr seam.
import { useEffect } from 'react';
import {
  useStore,
  connectSignalR,
  getHealth,
  listFiles,
  getModels,
  getSkills,
  getLlmKeyStatus,
  getEngagements,
} from '@auditorcopilot/shared';

/** Resolve {port,token} from the preload bridge and publish the bootstrap the shared client reads. */
export async function resolveBootstrap(): Promise<boolean> {
  const hub = (window as Window & { acHub?: { readBackendInfo: () => Promise<{ port: number; token: string; protocol?: 'http' | 'https' }> } }).acHub;
  if (!hub) return false;
  const info = await hub.readBackendInfo();
  if (!info?.port || !info?.token) return false;
  (window as Window & { __AC_BOOTSTRAP__?: { token: string; apiBase: string } }).__AC_BOOTSTRAP__ = {
    token: info.token,
    apiBase: `${info.protocol ?? 'https'}://127.0.0.1:${info.port}`,
  };
  return true;
}

/** Wire health/files/models/skills/engagements + SignalR into the shared store. Returns a cleanup. */
export function startSession(): () => void {
  const store = useStore.getState();

  const pollHealth = async () => {
    try {
      const h = await getHealth();
      store.setBackendReachable(true);
      store.setLlmOnline(h.llm === 'online');
    } catch {
      store.setBackendReachable(false);
      store.setLlmOnline(false);
    }
  };
  pollHealth();
  const interval = setInterval(pollHealth, 15_000);

  listFiles().then(store.setSourceFiles).catch(() => { /* health surfaces it */ });
  getModels().then((m) => store.setPresets(m.presets, m.defaultPresetId)).catch(() => {});
  getSkills().then(store.setSkills).catch(() => {});
  getLlmKeyStatus().then(store.setKeyStatus).catch(() => {});
  getEngagements().then((e) => store.setEngagements(e.engagements, e.active)).catch(() => {});

  const conn = connectSignalR({
    onLockChanged: (busy, runId) => store.setBusy(busy, runId),
    onRunStatus: (_r, _s, message) => store.addMessage({ type: 'status', text: message }),
    onTokenStream: (_r, delta) => store.appendNarration(delta),
    onProposalsReady: (_r, proposals) => {
      store.setProposals(proposals);
      store.addMessage({ type: 'status', text: `${proposals.length} proposal(s) ready.` });
    },
    onRunCompleted: (_r, terminalState, message, usage) => {
      if (usage) store.setTokenUsage(usage);
      if (message) store.addMessage({ type: terminalState === 'CompletedWithMessage' ? 'assistant' : 'status', text: message });
    },
    onRunFailed: (_r, code, message) =>
      store.setError(code === 'LLM_UNREACHABLE'
        ? 'AI reasoning unavailable — check your connection. Local data is untouched.'
        : (message ?? 'Run failed')),
    onFileRegistered: (file) => store.upsertSourceFile(file),
    onFileRemoved: (id) => store.removeSourceFile(id),
    onTieoutCompleted: (_r, result) => store.setTieOut(result),
    onIndexingStatus: (fileId, status) => store.setIndexStatus(fileId, status),
    onAnswerReady: (answer) => store.setAnswer(answer),
    onLlmStatus: (online) => store.setLlmOnline(online),
    onQueueStatus: (_r, position) => store.setQueuePosition(position > 0 ? position : null),
    // Phase 6 (§4.6): on an engagement switch, refresh files + skills + the engagement list.
    onEngagementChanged: () => {
      listFiles().then(store.setSourceFiles).catch(() => {});
      getSkills().then(store.setSkills).catch(() => {});
      getEngagements().then((e) => store.setEngagements(e.engagements, e.active)).catch(() => {});
    },
  });

  return () => {
    clearInterval(interval);
    conn.then((c) => c.stop()).catch(() => {});
  };
}

/** React hook form for App. */
export function useBackendSession() {
  useEffect(() => {
    let cleanup = () => {};
    resolveBootstrap().then(() => { cleanup = startSession(); }).catch(() => {});
    return () => cleanup();
  // eslint-disable-line react-hooks/exhaustive-deps
  }, []);
}
