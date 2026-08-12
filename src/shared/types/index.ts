export interface Bootstrap {
  token: string;
  apiBase: string;
}

export interface ProposalTarget {
  workbook: string;
  sheet: string;
  cell: string;
}

export interface DataCitation {
  kind: 'data';
  file: string;
  fullPath: string;
  sql: string;
  rowRange: string;
  matchConfidence?: number;  // Phase 2 (D29): fuzzy-match confidence, if any
  matchedOn?: string;        // Phase 2 (D29): the column matched on
}

export interface SelectionCitation {
  kind: 'selection';
  sheet: string;
  cells: string;
}

export type Citation = DataCitation | SelectionCitation;

export interface Proposal {
  proposalId: string;
  runId: string;
  action: string;
  target: ProposalTarget;
  valueKind: string;
  oldValue: string;
  newValue: string;
  reasoning: string;
  citations: Citation[];
}

export interface TokenUsage {
  promptTokens: number;
  completionTokens: number;
  estimatedCostUsd: number;
}

export type CardStatus = 'pending' | 'approved' | 'rejected' | 'stale' | 'busy';

export type FileKind = 'ledger' | 'bank' | 'invoice' | 'template' | 'document' | 'other';

// Phase 4 (§4.1)
export type Tier = 'engagement' | 'global';
export type IndexStatus =
  | 'unindexed' | 'queued' | 'parsing' | 'embedding' | 'ready' | 'failed' | 'not_indexable';

export interface SchemaColumn {
  name: string;
  type: string;
}

export interface SourceFile {
  id: string;
  fileName: string;
  filePath: string;
  fileHash?: string;
  kind: FileKind;
  isStale: boolean;
  rowCount?: number | null;
  schemaColumns: SchemaColumn[];
  addedAt?: string;
  // Phase 4 (§4.1): documents only
  tier?: Tier;
  indexStatus?: IndexStatus | null;
  hasTextLayer?: boolean;
}

// Phase 4 (§4.5/§4.9.1): a cited answer rendered by AnswerCard.
export interface AnswerCitation {
  chunkId: string;
  file: string;
  page: number;
  tier: Tier;
  heading?: string | null;
  snippet: string;
  suspicious: boolean;
}

export interface Answer {
  runId: string;
  answerText: string;
  anySuspicious: boolean;
  citations: AnswerCitation[];
}

export interface TieOutResult {
  arithmeticTiesOut: boolean;
  ledgerTotal: string;
  bankTotal: string;
  explained: string;
  unexplained: string;
  wpStatus: 'verified' | 'mismatch' | 'unverified';
  wpTotal?: string | null;
  unexplainedAboveMateriality: boolean;
  materialityStatus: 'configured' | 'unconfigured';
}

export interface HealthResponse {
  status: string;
  llm: string;
  auditChain: string;
  version: string;
}

// ── Phase 5 (§4.11) ──────────────────────────────────────────────────────────

export type RunMode = 'agent' | 'chat';

/** A selectable model preset (GET /api/models) — never carries keys/endpoints. */
export interface ModelPreset {
  id: string;
  displayName: string;
  provider: string;
  modelId: string;
}

/** Skill metadata (GET /api/skills) — progressive disclosure, no instructions. */
export interface SkillMeta {
  id: string;
  name: string;
  description: string;
  scope: string; // "global" | "engagement"
}

/** Per-provider key-configured status (GET /api/settings/llm-key-status) — boolean only. */
export interface KeyStatus {
  provider: string;
  configured: boolean;
}

// ── Phase 3.5: template bindings ──────────────────────────────────────────────

export type BindingSource = 'unbound' | 'column' | 'const' | 'today' | 'ask';

export interface TemplateBindingField {
  name: string;
  source: BindingSource;
  ref?: string | null;
  value?: string | null;
  offsetDays?: number | null;
  format?: string | null;
  askPrompt?: string | null;
}

export interface DataSourceBinding {
  fileId: string;
  filter?: string | null;
}

export interface TemplateBindingSet {
  schemaVersion: number;
  fields: TemplateBindingField[];
  dataSource?: DataSourceBinding | null;
}

// ── Phase 6 (§4.6): engagements (hub) ─────────────────────────────────────────

export interface Engagement {
  id: string;
  name: string;
  rootPath: string;
}

// ── Phase 6 (§4.5): audit-log viewer row (hub) ────────────────────────────────
// Phase 5 fields are nullable so the viewer tolerates pre-Phase-5 rows.
export interface AuditLogEntry {
  seq: number;
  tsUtc: string;
  runId: string;
  entryType: string;
  proposalId?: string | null;
  action?: string | null;
  status?: string | null;
  oldValue?: string | null;
  newValue?: string | null;
  modelUsed?: string | null;
  skillIds?: string | null;
  skillHash?: string | null;
  runMode?: string | null;
}
