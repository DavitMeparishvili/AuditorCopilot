// Phase 6 (§4.1, D71): presentation moved to @auditorcopilot/shared; this add-in wrapper injects the
// Excel selection capture (Office.js) + the shared postChat/cancelRun. Behavior is unchanged. The hub
// renders the same shared <ChatPanel> with an empty-selection stub instead (§4.4).
import React from 'react';
import { ChatPanel as SharedChatPanel } from '@auditorcopilot/shared';
import type { ChatActions } from '@auditorcopilot/shared';
import { captureSelection } from '../office/excel';
import { postChat, cancelRun } from '../api/client';

const actions: ChatActions = { captureSelection, postChat, cancelRun };

export function ChatPanel() {
  return <SharedChatPanel actions={actions} />;
}
