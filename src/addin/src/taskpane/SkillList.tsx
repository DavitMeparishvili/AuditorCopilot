// Phase 6 (§4.1, D71): the presentation moved to @auditorcopilot/shared; this add-in wrapper injects
// the data fetch from the add-in's (mockable) api/client seam. Behavior is unchanged.
import React from 'react';
import { SkillList as SharedSkillList } from '@auditorcopilot/shared';
import { getSkills } from '../api/client';

export function SkillList() {
  return <SharedSkillList loadSkills={getSkills} />;
}
