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

export interface HealthResponse {
  status: string;
  llm: string;
  auditChain: string;
  version: string;
}
