// Phase 6 (§4.1, D71): the shared domain types moved to @auditorcopilot/shared. Re-exported unchanged
// so `import type { ... } from '../types'` keeps resolving across the add-in.
export * from '@auditorcopilot/shared/types';
