import * as signalR from "@microsoft/signalr";
import { getBootstrap, mapFile, mapTieOut } from "../api/client";
import type {
  Answer,
  AnswerCitation,
  IndexStatus,
  Proposal,
  SourceFile,
  TieOutResult,
  TokenUsage,
} from "../types";

export interface SignalRHandlers {
  onRunStarted?: (runId: string) => void;
  onRunStatus?: (runId: string, step: number, message: string) => void;
  onTokenStream?: (runId: string, delta: string) => void;
  onProposalsReady?: (runId: string, proposals: Proposal[]) => void;
  onRunCompleted?: (
    runId: string,
    terminalState: string,
    message?: string,
    usage?: TokenUsage,
  ) => void;
  onRunFailed?: (runId: string, code: string, message: string) => void;
  onLockChanged?: (busy: boolean, activeRunId: string | null) => void;
  // Phase 2
  onFileRegistered?: (file: SourceFile) => void;
  onFileRemoved?: (id: string) => void;
  onTieoutCompleted?: (runId: string, result: TieOutResult) => void;
  // Phase 4
  onIndexingStatus?: (
    fileId: string,
    status: IndexStatus,
    chunkCount?: number,
    error?: string,
  ) => void;
  onAnswerReady?: (answer: Answer) => void;

  // Phase 5
  onLlmStatus?: (online: boolean) => void;
  onQueueStatus?: (runId: string, position: number) => void;

  // Phase 6 (§4.6): active-engagement switch — both surfaces refresh files/skills.
  onEngagementChanged?: (rootPath: string) => void;
}

interface RawAnswerCitation {
  chunkId: string;
  file: string;
  page: number;
  tier: "engagement" | "global";
  heading?: string | null;
  snippet: string;
  suspicious: boolean;
}

export async function connectSignalR(
  handlers: SignalRHandlers,
): Promise<signalR.HubConnection> {
  const { apiBase, token } = getBootstrap();

  const connection = new signalR.HubConnectionBuilder()
    .withUrl(`${apiBase}/hubs/session`, {
      accessTokenFactory: () => token,
    })
    .withAutomaticReconnect()
    .configureLogging(signalR.LogLevel.Warning)
    .build();

  if (handlers.onRunStarted)
    connection.on("runStarted", (d: { runId: string }) =>
      handlers.onRunStarted!(d.runId),
    );
  if (handlers.onRunStatus)
    connection.on(
      "runStatus",
      (d: { runId: string; step: number; message: string }) =>
        handlers.onRunStatus!(d.runId, d.step, d.message),
    );
  if (handlers.onTokenStream)
    connection.on("tokenStream", (d: { runId: string; delta: string }) =>
      handlers.onTokenStream!(d.runId, d.delta),
    );
  if (handlers.onProposalsReady)
    connection.on(
      "proposalsReady",
      (d: { runId: string; proposals: Proposal[] }) =>
        handlers.onProposalsReady!(d.runId, d.proposals),
    );
  if (handlers.onRunCompleted)
    connection.on(
      "runCompleted",
      (d: {
        runId: string;
        terminalState: string;
        message?: string;
        usage?: TokenUsage;
      }) =>
        handlers.onRunCompleted!(d.runId, d.terminalState, d.message, d.usage),
    );
  if (handlers.onRunFailed)
    connection.on(
      "runFailed",
      (d: { runId: string; code: string; message: string }) =>
        handlers.onRunFailed!(d.runId, d.code, d.message),
    );
  if (handlers.onLockChanged)
    connection.on("lockChanged", (d: { busy: boolean; activeRunId?: string }) =>
      handlers.onLockChanged!(d.busy, d.activeRunId ?? null),
    );

  if (handlers.onFileRegistered)
    connection.on(
      "fileRegistered",
      (d: { file: Parameters<typeof mapFile>[0] }) =>
        handlers.onFileRegistered!(mapFile(d.file)),
    );
  if (handlers.onFileRemoved)
    connection.on("fileRemoved", (d: { id: string }) =>
      handlers.onFileRemoved!(d.id),
    );
  if (handlers.onTieoutCompleted)
    connection.on(
      "tieoutCompleted",
      (d: { runId: string; result: Parameters<typeof mapTieOut>[0] }) =>
        handlers.onTieoutCompleted!(d.runId, mapTieOut(d.result)),
    );

  if (handlers.onIndexingStatus)
    connection.on(
      "indexingStatus",
      (d: {
        fileId: string;
        status: IndexStatus;
        chunkCount?: number;
        error?: string;
      }) =>
        handlers.onIndexingStatus!(d.fileId, d.status, d.chunkCount, d.error),
    );
  if (handlers.onAnswerReady)
    connection.on(
      "answerReady",
      (d: {
        runId: string;
        answerText: string;
        anySuspicious: boolean;
        citations: RawAnswerCitation[];
      }) =>
        handlers.onAnswerReady!({
          runId: d.runId,
          answerText: d.answerText,
          anySuspicious: d.anySuspicious,
          citations: (d.citations ?? []).map(
            (c): AnswerCitation => ({
              chunkId: c.chunkId,
              file: c.file,
              page: c.page,
              tier: c.tier,
              heading: c.heading ?? null,
              snippet: c.snippet,
              suspicious: c.suspicious,
            }),
          ),
        }),
    );

  if (handlers.onLlmStatus)
    connection.on("llmStatus", (d: { online: boolean }) =>
      handlers.onLlmStatus!(d.online),
    );
  if (handlers.onQueueStatus)
    connection.on("queueStatus", (d: { runId: string; position: number }) =>
      handlers.onQueueStatus!(d.runId, d.position),
    );
  if (handlers.onEngagementChanged)
    connection.on("engagementChanged", (d: { rootPath: string }) =>
      handlers.onEngagementChanged!(d.rootPath),
    );

  await connection.start();
  return connection;
}
