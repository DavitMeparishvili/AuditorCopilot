// Phase 6 (§4.3, D70). Middle pane — "drive the agent". Mounts the SAME shared <ChatPanel> the add-in
// renders (with <ModelSwitcher>/<ModeToggle> docked in its input bar). The hub has no Office.js, so the
// selection capture is an empty stub — a hub run operates over the engagement's registered files, not an
// Excel selection (§4.4).
import React from 'react';
import { ChatPanel, type ChatActions, postChat, cancelRun, dark } from '@auditorcopilot/shared';

/** Hub chat actions: empty selection (no workbook), shared postChat/cancelRun over the token-authed API. */
export const hubChatActions: ChatActions = {
  captureSelection: async () => ({ workbook: '', sheet: '', rangeA1: '', values: [] }),
  postChat,
  cancelRun,
};

export function MiddlePane() {
  return <ChatPanel actions={hubChatActions} theme={dark} />;
}
