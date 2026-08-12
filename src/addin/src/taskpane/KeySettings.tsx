// Phase 6 (§4.1, D71): presentation moved to @auditorcopilot/shared; this add-in wrapper injects the
// load/save from the add-in's (mockable) api/client seam. Behavior is unchanged.
import React from 'react';
import { KeySettings as SharedKeySettings } from '@auditorcopilot/shared';
import { getLlmKeyStatus, setLlmKey } from '../api/client';

export function KeySettings() {
  return <SharedKeySettings loadStatus={getLlmKeyStatus} saveKey={setLlmKey} />;
}
