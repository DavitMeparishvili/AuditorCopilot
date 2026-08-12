// Phase 6 (§4.3, §4.7, §4.8, D70/D76/D77). The hub shell: three-pane workspace (left nav/context ·
// middle agent-chat · right diff/proposal review) in the locked dark-first aesthetic, with the Ctrl/Cmd+K
// command palette and the responsive collapse to the add-in's single-column layout. It holds no
// state-of-record (D74) — every panel reflects the shared backend store.
import React, { useState } from 'react';
import { useStore, OfflineBanner } from '@auditorcopilot/shared';
import { ThreePaneLayout } from './layout/ThreePaneLayout';
import { LeftPane } from './layout/LeftPane';
import { MiddlePane } from './layout/MiddlePane';
import { RightPane } from './layout/RightPane';
import { AuditLogViewer } from './panels/AuditLogViewer';
import { CommandPalette, type Command } from './panels/CommandPalette';
import { useBackendSession } from './session';

type RightView = 'proposals' | 'audit';

export function App({ widthOverride }: { widthOverride?: number }) {
  useBackendSession();
  const [rightView, setRightView] = useState<RightView>('proposals');
  const { resetRun, skills, toggleSkill, presets, setSelectedPresetId } = useStore();

  const newThread = () => { resetRun(); useStore.getState().setProposals([]); };

  // §4.7 palette commands: new thread, jump to audit log, toggle skill, switch preset.
  const commands: Command[] = [
    { id: 'new-thread', label: 'New thread', run: newThread },
    { id: 'jump-audit', label: 'Jump to audit log', run: () => setRightView('audit') },
    { id: 'view-proposals', label: 'Show proposals', run: () => setRightView('proposals') },
    ...skills.map((s) => ({ id: `toggle-skill-${s.id}`, label: `Toggle skill: ${s.name}`, run: () => toggleSkill(s.id) })),
    ...presets.map((p) => ({ id: `preset-${p.id}`, label: `Switch model: ${p.displayName}`, run: () => setSelectedPresetId(p.id) })),
  ];

  const right =
    rightView === 'audit'
      ? <AuditLogViewer />
      : <RightPane onJumpToAudit={() => setRightView('audit')} />;

  return (
    <>
      <OfflineBanner />
      <ThreePaneLayout
        widthOverride={widthOverride}
        left={<LeftPane onNewThread={newThread} onSelectThread={() => setRightView('proposals')} />}
        middle={<MiddlePane />}
        right={right}
      />
      <CommandPalette commands={commands} />
    </>
  );
}

export default App;
