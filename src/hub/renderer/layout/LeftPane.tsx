// Phase 6 (§4.3, §4.5, D70/D78). Left pane — "what am I working on". Engagement switcher · New thread ·
// Skills · Automations (disabled Release-2 placeholder, §6.9) · threads/history · file manager · plus the
// hub's key/preset config. SkillList/KeySettings are the SAME shared components, with the hub's own
// (shared) data fetchers injected.
import React from 'react';
import { SkillList, KeySettings, ModelSwitcher, getSkills, getLlmKeyStatus, setLlmKey, dark } from '@auditorcopilot/shared';
import { EngagementManager } from '../panels/EngagementManager';
import { FileManager } from '../panels/FileManager';
import { ThreadHistory } from '../panels/ThreadHistory';

export function LeftPane({ onNewThread, onSelectThread }: { onNewThread?: () => void; onSelectThread?: (runId: string) => void }) {
  const sectionTitle: React.CSSProperties = { fontSize: 11, color: dark.textMuted, textTransform: 'uppercase', letterSpacing: 0.5, padding: '8px 12px 2px' };

  return (
    <div style={{ display: 'flex', flexDirection: 'column', height: '100%', fontSize: 12 }} data-testid="left-pane-content">
      <EngagementManager />

      <button
        onClick={onNewThread}
        data-testid="new-thread"
        style={{ margin: '8px 12px', padding: '6px 10px', background: dark.accent, color: '#0A0A0A', border: 'none', borderRadius: 4, cursor: 'pointer', fontWeight: 600, fontSize: 12 }}
      >
        + New thread
      </button>

      <ThreadHistory onSelect={onSelectThread} />

      <div style={sectionTitle}>Skills</div>
      <SkillList loadSkills={getSkills} />

      {/* Automations — Release-2 placeholder, rendered disabled (§6.9). */}
      <div style={sectionTitle}>Automations</div>
      <div data-testid="automations-disabled" aria-disabled="true" style={{ padding: '4px 12px', color: dark.textMuted, opacity: 0.5, fontSize: 12 }}>
        Workflow builder — coming in Release 2
      </div>

      <FileManager />

      <div style={sectionTitle}>Model & keys</div>
      <div style={{ padding: '4px 12px' }}><ModelSwitcher /></div>
      <KeySettings loadStatus={getLlmKeyStatus} saveKey={setLlmKey} />
    </div>
  );
}
