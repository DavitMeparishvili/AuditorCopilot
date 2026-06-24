import React, { useEffect, useState } from 'react';
import { getBootstrap, getHealth, getModels, getSkills, listFiles } from '../api/client';
import { connectSignalR } from '../api/signalr';
import { useStore } from '../store/useStore';
import { StatusBar } from './StatusBar';
import { ChatPanel } from './ChatPanel';
import { ProposalList } from './ProposalList';
import { AnswerCard } from './AnswerCard';
import { ErrorBanner } from './ErrorBanner';
import { SourceDocumentList } from './SourceDocumentList';
import { TieOutCard } from './TieOutCard';
import { OfflineBanner } from './OfflineBanner';
import { SkillList } from './SkillList';
import { KeySettings } from './KeySettings';

const styles: Record<string, React.CSSProperties> = {
  root: { display: 'flex', flexDirection: 'column', height: '100vh', overflow: 'hidden' },
  errorPane: {
    display: 'flex',
    alignItems: 'center',
    justifyContent: 'center',
    height: '100vh',
    padding: 24,
    textAlign: 'center',
    color: '#D83B01',
    flexDirection: 'column',
    gap: 8,
  },
  body: { flex: 1, display: 'flex', flexDirection: 'column', overflow: 'hidden' },
};

export default function App() {
  const [bootstrapMissing, setBootstrapMissing] = useState(false);
  const {
    setBackendReachable,
    setLlmOnline,
    setBusy,
    appendNarration,
    addMessage,
    setProposals,
    setError,
    setTokenUsage,
    setSourceFiles,
    upsertSourceFile,
    removeSourceFile,
    setTieOut,
    setAnswer,
    setIndexStatus,
    setPresets,
    setSkills,
    setQueuePosition,
    sourceFiles,
    lastError,
  } = useStore();

  useEffect(() => {
    let bootstrap;
    try {
      bootstrap = getBootstrap();
    } catch {
      setBootstrapMissing(true);
      return;
    }

    // Poll health every 15 s
    const pollHealth = async () => {
      try {
        const h = await getHealth();
        setBackendReachable(true);
        setLlmOnline(h.llm === 'online');
      } catch {
        setBackendReachable(false);
        setLlmOnline(false);
      }
    };
    pollHealth();
    const interval = setInterval(pollHealth, 15_000);

    // Load registered source files (Phase 2)
    listFiles().then(setSourceFiles).catch(() => { /* backend may be down; health poll surfaces it */ });

    // Phase 5: load model presets + skills (SkillList/KeySettings also self-load their data).
    getModels().then((m) => setPresets(m.presets, m.defaultPresetId)).catch(() => { /* surfaced by health */ });
    getSkills().then(setSkills).catch(() => { /* surfaced by health */ });

    // Connect SignalR
    connectSignalR({
      onLockChanged: (busy, runId) => setBusy(busy, runId),
      onRunStatus: (_runId, _step, message) => addMessage({ type: 'status', text: message }),
      onTokenStream: (_runId, delta) => appendNarration(delta),
      onProposalsReady: (_runId, proposals) => {
        setProposals(proposals);
        addMessage({ type: 'status', text: `${proposals.length} proposal(s) ready.` });
      },
      onRunCompleted: (_runId, terminalState, message, usage) => {
        if (usage) setTokenUsage(usage);
        if (message) {
          // A conversational reply (e.g. a clarifying question) is recorded as an assistant turn
          // so the next send replays it as history; other terminal messages stay as status noise.
          addMessage({
            type: terminalState === 'CompletedWithMessage' ? 'assistant' : 'status',
            text: message,
          });
        }
        if (terminalState !== 'ProposalsReady') {
          addMessage({ type: 'status', text: `Run ${terminalState}.` });
        }
      },
      onRunFailed: (_runId, code, message) => {
        if (code === 'LLM_UNREACHABLE') {
          setError('AI reasoning unavailable — check your connection. Local data is untouched.');
        } else {
          setError(message ?? 'Run failed');
        }
      },
      onFileRegistered: (file) => upsertSourceFile(file),
      onFileRemoved: (id) => removeSourceFile(id),
      onTieoutCompleted: (_runId, result) => setTieOut(result),
      // Phase 4: index-status dots + cited answers.
      onIndexingStatus: (fileId, status) => setIndexStatus(fileId, status),
      onAnswerReady: (answer) => {
        setAnswer(answer);
        addMessage({ type: 'status', text: `Cited answer ready (${answer.citations.length} source(s)).` });
      },
      // Phase 5: proactive AI-dot + run-lock queue position.
      onLlmStatus: (online) => setLlmOnline(online),
      onQueueStatus: (_runId, position) => setQueuePosition(position > 0 ? position : null),
    }).catch(() => {
      setBackendReachable(false);
    });

    return () => clearInterval(interval);
  // eslint-disable-next-line react-hooks/exhaustive-deps
  }, []);

  if (bootstrapMissing) {
    return (
      <div style={styles.errorPane} data-testid="bootstrap-error">
        <strong>AuditorCopilot could not start.</strong>
        <span>
          This page must be opened through the AuditorCopilot add-in served from the local backend.
          Direct access is not supported.
        </span>
      </div>
    );
  }

  const hasReconFiles = sourceFiles.some((f) => f.kind === 'ledger') && sourceFiles.some((f) => f.kind === 'bank');

  return (
    <div style={styles.root}>
      <StatusBar />
      <OfflineBanner />
      <SourceDocumentList />
      <SkillList />
      <KeySettings />
      <div style={styles.body}>
        {lastError && (
          <ErrorBanner
            message={lastError}
            onDismiss={() => useStore.getState().setError(null)}
          />
        )}
        <ChatPanel />
        <AnswerCard />
        <ProposalList />
        {hasReconFiles && <TieOutCard />}
      </div>
    </div>
  );
}
