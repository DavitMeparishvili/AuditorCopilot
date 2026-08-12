// Phase 6 (§4.1, D71): the Zustand store moved to @auditorcopilot/shared (the single backend-reflective
// store both surfaces share). Re-exported unchanged so `import { useStore } from '../store/useStore'`
// keeps resolving to the one shared singleton.
export { useStore } from '@auditorcopilot/shared/state/store';
export type { StatusMessage } from '@auditorcopilot/shared/state/store';
