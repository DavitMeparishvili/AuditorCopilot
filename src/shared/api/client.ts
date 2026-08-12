import type { AuditLogEntry, Bootstrap, Engagement, FileKind, HealthResponse, IndexStatus, KeyStatus, ModelPreset, RunMode, SkillMeta, SourceFile, TemplateBindingSet, Tier, TieOutResult } from '../types';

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
  // Phase 5 (§4.10): all optional; backend defaults preserve current behavior.
  presetId?: string;
  mode?: RunMode;
  enabledSkillIds?: string[];
}): Promise<{ run_id: string; queued?: boolean; position?: number }> {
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
  return res.json() as Promise<{ run_id: string; queued?: boolean; position?: number }>;
}

// ── Phase 5 (§4.11): models, skills, BYO-key ─────────────────────────────────

export async function getModels(): Promise<{ presets: ModelPreset[]; defaultPresetId: string }> {
  const res = await apiFetch('/api/models');
  if (!res.ok) throw await readError(res, 'Get models failed');
  return res.json() as Promise<{ presets: ModelPreset[]; defaultPresetId: string }>;
}

export async function getSkills(): Promise<SkillMeta[]> {
  const res = await apiFetch('/api/skills');
  if (!res.ok) throw await readError(res, 'Get skills failed');
  const data = (await res.json()) as { skills: SkillMeta[] };
  return data.skills ?? [];
}

export async function getLlmKeyStatus(): Promise<KeyStatus[]> {
  const res = await apiFetch('/api/settings/llm-key-status');
  if (!res.ok) throw await readError(res, 'Get key status failed');
  const data = (await res.json()) as { providers: KeyStatus[] };
  return data.providers ?? [];
}

export async function setLlmKey(provider: string, apiKey: string): Promise<void> {
  const res = await apiFetch('/api/settings/llm-key', {
    method: 'PUT',
    body: JSON.stringify({ provider, apiKey }),
  });
  if (!res.ok) throw await readError(res, 'Set key failed');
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
  tier?: Tier;
  index_status?: IndexStatus | null;
  has_text_layer?: boolean;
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
    tier: r.tier,
    indexStatus: r.index_status ?? null,
    hasTextLayer: r.has_text_layer,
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

export async function registerFile(filePath: string, kind: FileKind, tier: Tier = 'engagement'): Promise<SourceFile> {
  const res = await apiFetch('/api/files', {
    method: 'POST',
    body: JSON.stringify({ filePath, kind, tier }),
  });
  if (!res.ok) throw await readError(res, 'Register file failed');
  return mapFile((await res.json()) as RawFile);
}

/** Phase 4 (§4.9): re-enqueue a document for indexing. */
export async function reindexFile(id: string): Promise<void> {
  const res = await apiFetch(`/api/files/${id}/reindex`, { method: 'POST' });
  if (!res.ok) throw await readError(res, 'Reindex failed');
}

export async function removeFile(id: string): Promise<void> {
  const res = await apiFetch(`/api/files/${id}`, { method: 'DELETE' });
  if (!res.ok && res.status !== 404) throw await readError(res, 'Remove file failed');
}

// ── Phase 3.5: template bindings ──────────────────────────────────────────────

interface RawBindingField {
  name: string;
  source: string;
  ref?: string | null;
  value?: string | null;
  offsetDays?: number | null;
  format?: string | null;
  askPrompt?: string | null;
}

interface RawBindings {
  schema_version: number;
  fields: RawBindingField[];
  data_source?: { file_id: string; filter?: string | null } | null;
}

function mapBindings(r: RawBindings): TemplateBindingSet {
  return {
    schemaVersion: r.schema_version,
    fields: (r.fields ?? []).map((f) => ({
      name: f.name,
      source: f.source as TemplateBindingSet['fields'][number]['source'],
      ref: f.ref ?? null,
      value: f.value ?? null,
      offsetDays: f.offsetDays ?? null,
      format: f.format ?? null,
      askPrompt: f.askPrompt ?? null,
    })),
    dataSource: r.data_source
      ? { fileId: r.data_source.file_id, filter: r.data_source.filter ?? null }
      : null,
  };
}

export async function getBindings(fileId: string): Promise<TemplateBindingSet> {
  const res = await apiFetch(`/api/files/${fileId}/bindings`);
  if (!res.ok) throw await readError(res, 'Get bindings failed');
  return mapBindings((await res.json()) as RawBindings);
}

export async function putBindings(
  fileId: string,
  bindings: TemplateBindingSet
): Promise<TemplateBindingSet> {
  const body = {
    fields: bindings.fields.map((f) => ({
      name: f.name,
      source: f.source,
      ref: f.ref ?? null,
      value: f.value ?? null,
      offsetDays: f.offsetDays ?? null,
      format: f.format ?? null,
      askPrompt: f.askPrompt ?? null,
    })),
    dataSource: bindings.dataSource
      ? { fileId: bindings.dataSource.fileId, filter: bindings.dataSource.filter ?? null }
      : null,
  };
  const res = await apiFetch(`/api/files/${fileId}/bindings`, {
    method: 'PUT',
    body: JSON.stringify(body),
  });
  if (!res.ok) throw await readError(res, 'Put bindings failed');
  return mapBindings((await res.json()) as RawBindings);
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

// ── Phase 6 (§4.6): engagements (hub-only API; same token-authed seam) ─────────

export async function getEngagements(): Promise<{ active: string; engagements: Engagement[] }> {
  const res = await apiFetch('/api/engagements');
  if (!res.ok) throw await readError(res, 'List engagements failed');
  return res.json() as Promise<{ active: string; engagements: Engagement[] }>;
}

export async function registerEngagement(name: string, rootPath: string): Promise<Engagement> {
  const res = await apiFetch('/api/engagements', {
    method: 'POST',
    body: JSON.stringify({ name, rootPath }),
  });
  if (!res.ok) throw await readError(res, 'Register engagement failed');
  return res.json() as Promise<Engagement>;
}

export async function setActiveEngagement(id: string): Promise<{ active: string; rootPath: string }> {
  const res = await apiFetch('/api/engagements/active', {
    method: 'PUT',
    body: JSON.stringify({ id }),
  });
  if (!res.ok) throw await readError(res, 'Switch engagement failed');
  return res.json() as Promise<{ active: string; rootPath: string }>;
}

// ── Phase 6 (§4.5): read-only audit-log projection for the hub's viewer ────────

interface RawAuditRow {
  seq: number;
  ts_utc: string;
  run_id: string;
  entry_type: string;
  proposal_id?: string | null;
  action?: string | null;
  status?: string | null;
  old_value?: string | null;
  new_value?: string | null;
  model_used?: string | null;
  skill_ids?: string | null;
  skill_hash?: string | null;
  run_mode?: string | null;
}

export async function getAuditLog(limit = 200): Promise<{ entries: AuditLogEntry[]; chainVerified: boolean }> {
  const res = await apiFetch(`/api/audit/log?limit=${limit}`);
  if (!res.ok) throw await readError(res, 'Get audit log failed');
  const data = (await res.json()) as { entries: RawAuditRow[]; chainVerified: boolean };
  return {
    chainVerified: data.chainVerified,
    entries: (data.entries ?? []).map((r): AuditLogEntry => ({
      seq: r.seq,
      tsUtc: r.ts_utc,
      runId: r.run_id,
      entryType: r.entry_type,
      proposalId: r.proposal_id ?? null,
      action: r.action ?? null,
      status: r.status ?? null,
      oldValue: r.old_value ?? null,
      newValue: r.new_value ?? null,
      modelUsed: r.model_used ?? null,
      skillIds: r.skill_ids ?? null,
      skillHash: r.skill_hash ?? null,
      runMode: r.run_mode ?? null,
    })),
  };
}
