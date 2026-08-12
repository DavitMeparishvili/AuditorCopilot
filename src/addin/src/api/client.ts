// Phase 6 (§4.1, D71): the API client now lives in @auditorcopilot/shared and is consumed UNCHANGED.
// This add-in module is a thin, explicit re-export so the existing `jest.mock('../api/client')` seam
// (and every test asserting calls on these functions) keeps working without assertion edits.
export {
  getBootstrap,
  postChat,
  getModels,
  getSkills,
  getLlmKeyStatus,
  setLlmKey,
  postCommit,
  cancelRun,
  getHealth,
  mapFile,
  mapTieOut,
  listFiles,
  registerFile,
  reindexFile,
  removeFile,
  getBindings,
  putBindings,
  postTieOut,
  getEngagements,
  registerEngagement,
  setActiveEngagement,
} from '@auditorcopilot/shared/api/client';
export type { SelectionPayload, ChatTurn } from '@auditorcopilot/shared/api/client';
