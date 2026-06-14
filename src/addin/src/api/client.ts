import type { Bootstrap, HealthResponse } from '../types';

let _bootstrap: Bootstrap | null = null;

export function getBootstrap(): Bootstrap {
  if (_bootstrap) return _bootstrap;
  const b = (window as Window & { __AC_BOOTSTRAP__?: Bootstrap }).__AC_BOOTSTRAP__;
  if (!b?.token || !b?.apiBase) throw new Error('AC_BOOTSTRAP_MISSING');
  _bootstrap = b;
  return _bootstrap;
}

async function apiFetch(path: string, options?: RequestInit): Promise<Response> {
  const { token, apiBase } = getBootstrap();
  return fetch(`${apiBase}${path}`, {
    ...options,
    headers: {
      'Content-Type': 'application/json',
      Authorization: `Bearer ${token}`,
      ...(options?.headers ?? {}),
    },
  });
}

export interface SelectionPayload {
  workbook: string;
  sheet: string;
  rangeA1: string;
  hasHeaders: boolean;
  values: (string | number | boolean | null)[][];
}

export async function postChat(payload: {
  prompt: string;
  selection: SelectionPayload;
}): Promise<{ run_id: string }> {
  const res = await apiFetch('/api/audit/chat', {
    method: 'POST',
    body: JSON.stringify(payload),
  });
  if (!res.ok) {
    const err: { error?: { code?: string; message?: string } } = await res.json().catch(() => ({}));
    throw Object.assign(
      new Error(err?.error?.message ?? 'Chat failed'),
      { code: err?.error?.code ?? 'UNKNOWN', status: res.status }
    );
  }
  return res.json() as Promise<{ run_id: string }>;
}

export async function postCommit(payload: {
  proposalId: string;
  decision: 'approved' | 'rejected' | 'stale';
  writtenValue?: string;
  runId?: string;
}): Promise<{ logged: boolean; seq: number }> {
  const res = await apiFetch('/api/audit/commit', {
    method: 'POST',
    body: JSON.stringify(payload),
  });
  if (!res.ok) {
    const err: { error?: { code?: string; message?: string } } = await res.json().catch(() => ({}));
    throw Object.assign(
      new Error(err?.error?.message ?? 'Commit failed'),
      { code: err?.error?.code ?? 'UNKNOWN' }
    );
  }
  return res.json() as Promise<{ logged: boolean; seq: number }>;
}

export async function cancelRun(runId: string): Promise<void> {
  await apiFetch(`/api/audit/runs/${runId}/cancel`, { method: 'POST' });
}

export async function getHealth(): Promise<HealthResponse> {
  const { apiBase } = getBootstrap();
  const res = await fetch(`${apiBase}/healthz`);
  return res.json() as Promise<HealthResponse>;
}
