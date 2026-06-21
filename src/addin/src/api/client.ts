import type { Bootstrap, FileKind, HealthResponse, SourceFile, TieOutResult } from '../types';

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

export interface ChatTurn {
  role: 'user' | 'assistant';
  content: string;
}

export async function postChat(payload: {
  prompt: string;
  selection: SelectionPayload;
  history?: ChatTurn[];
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

// ── Phase 2: source files + tie-out (responses are snake_case; mapped to camelCase here) ──

interface RawFile {
  id: string;
  file_name: string;
  file_path: string;
  file_hash?: string;
  kind: FileKind;
  is_stale: boolean;
  row_count?: number | null;
  schema_columns: { name: string; type: string }[];
  added_at?: string;
}

export function mapFile(r: RawFile): SourceFile {
  return {
    id: r.id,
    fileName: r.file_name,
    filePath: r.file_path,
    fileHash: r.file_hash,
    kind: r.kind,
    isStale: r.is_stale,
    rowCount: r.row_count ?? null,
    schemaColumns: r.schema_columns ?? [],
    addedAt: r.added_at,
  };
}

interface RawTieOut {
  arithmetic_ties_out: boolean;
  ledger_total: string;
  bank_total: string;
  explained: string;
  unexplained: string;
  wp_status: 'verified' | 'mismatch' | 'unverified';
  wp_total?: string | null;
  unexplained_above_materiality: boolean;
  materiality_status: 'configured' | 'unconfigured';
}

export function mapTieOut(r: RawTieOut): TieOutResult {
  return {
    arithmeticTiesOut: r.arithmetic_ties_out,
    ledgerTotal: r.ledger_total,
    bankTotal: r.bank_total,
    explained: r.explained,
    unexplained: r.unexplained,
    wpStatus: r.wp_status,
    wpTotal: r.wp_total ?? null,
    unexplainedAboveMateriality: r.unexplained_above_materiality,
    materialityStatus: r.materiality_status,
  };
}

async function readError(res: Response, fallback: string): Promise<Error> {
  const err: { error?: { code?: string; message?: string } } = await res.json().catch(() => ({}));
  return Object.assign(new Error(err?.error?.message ?? fallback), {
    code: err?.error?.code ?? 'UNKNOWN',
    status: res.status,
  });
}

export async function listFiles(): Promise<SourceFile[]> {
  const res = await apiFetch('/api/files');
  if (!res.ok) throw await readError(res, 'List files failed');
  const data = (await res.json()) as { files: RawFile[] };
  return data.files.map(mapFile);
}

export async function registerFile(filePath: string, kind: FileKind): Promise<SourceFile> {
  const res = await apiFetch('/api/files', {
    method: 'POST',
    body: JSON.stringify({ filePath, kind }),
  });
  if (!res.ok) throw await readError(res, 'Register file failed');
  return mapFile((await res.json()) as RawFile);
}

export async function removeFile(id: string): Promise<void> {
  const res = await apiFetch(`/api/files/${id}`, { method: 'DELETE' });
  if (!res.ok && res.status !== 404) throw await readError(res, 'Remove file failed');
}

export async function postTieOut(payload: {
  runId: string;
  ledgerFileId: string;
  bankFileId: string;
  wpTotal?: string | null;
}): Promise<TieOutResult> {
  const res = await apiFetch('/api/reconciliation/tieout', {
    method: 'POST',
    body: JSON.stringify(payload),
  });
  if (!res.ok) throw await readError(res, 'Tie-out failed');
  return mapTieOut((await res.json()) as RawTieOut);
}
