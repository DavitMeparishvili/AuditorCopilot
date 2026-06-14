import * as signalR from '@microsoft/signalr';
import { getBootstrap } from './client';
import type { Proposal, TokenUsage } from '../types';

export interface SignalRHandlers {
  onRunStarted?: (runId: string) => void;
  onRunStatus?: (runId: string, step: number, message: string) => void;
  onTokenStream?: (runId: string, delta: string) => void;
  onProposalsReady?: (runId: string, proposals: Proposal[]) => void;
  onRunCompleted?: (runId: string, terminalState: string, message?: string, usage?: TokenUsage) => void;
  onRunFailed?: (runId: string, code: string, message: string) => void;
  onLockChanged?: (busy: boolean, activeRunId: string | null) => void;
}

export async function connectSignalR(handlers: SignalRHandlers): Promise<signalR.HubConnection> {
  const { apiBase, token } = getBootstrap();

  const connection = new signalR.HubConnectionBuilder()
    .withUrl(`${apiBase}/hubs/session`, {
      accessTokenFactory: () => token,
    })
    .withAutomaticReconnect()
    .configureLogging(signalR.LogLevel.Warning)
    .build();

  if (handlers.onRunStarted)
    connection.on('runStarted', (d: { runId: string }) => handlers.onRunStarted!(d.runId));
  if (handlers.onRunStatus)
    connection.on('runStatus', (d: { runId: string; step: number; message: string }) =>
      handlers.onRunStatus!(d.runId, d.step, d.message));
  if (handlers.onTokenStream)
    connection.on('tokenStream', (d: { runId: string; delta: string }) =>
      handlers.onTokenStream!(d.runId, d.delta));
  if (handlers.onProposalsReady)
    connection.on('proposalsReady', (d: { runId: string; proposals: Proposal[] }) =>
      handlers.onProposalsReady!(d.runId, d.proposals));
  if (handlers.onRunCompleted)
    connection.on('runCompleted', (d: { runId: string; terminalState: string; message?: string; usage?: TokenUsage }) =>
      handlers.onRunCompleted!(d.runId, d.terminalState, d.message, d.usage));
  if (handlers.onRunFailed)
    connection.on('runFailed', (d: { runId: string; code: string; message: string }) =>
      handlers.onRunFailed!(d.runId, d.code, d.message));
  if (handlers.onLockChanged)
    connection.on('lockChanged', (d: { busy: boolean; activeRunId?: string }) =>
      handlers.onLockChanged!(d.busy, d.activeRunId ?? null));

  await connection.start();
  return connection;
}
