import React, { useEffect } from 'react';
import { useStore } from '../state/store';
import type { SkillMeta } from '../types';

const styles: Record<string, React.CSSProperties> = {
  panel: { padding: '6px 12px', borderBottom: '1px solid #EDEBE9', fontSize: 12 },
  header: { fontWeight: 600, color: '#323130', marginBottom: 4 },
  row: { display: 'flex', alignItems: 'flex-start', gap: 6, padding: '2px 0' },
  badge: {
    fontSize: 10,
    padding: '0 4px',
    borderRadius: 2,
    background: '#EDEBE9',
    color: '#605E5C',
    marginLeft: 4,
    whiteSpace: 'nowrap',
  },
  desc: { color: '#605E5C' },
};

/**
 * Phase 5 (§4.11): skill toggles from GET /api/skills (id/name/description/scope, with a
 * [global]/[engagement] badge). Enabled ids go out as `enabledSkillIds`. v1 re-fetches on panel open
 * so a dropped-in skill appears live.
 *
 * Phase 6 (§4.1, D71): surface-agnostic. The data fetch is injected via `loadSkills` so the component
 * carries no Office.js/Electron assumption — the add-in wires its own `getSkills`, the hub wires the
 * same shared `getSkills`. Identical render in both surfaces.
 */
export function SkillList({ loadSkills }: { loadSkills?: () => Promise<SkillMeta[]> }) {
  const { skills, enabledSkillIds, setSkills, toggleSkill } = useStore();

  useEffect(() => {
    if (!loadSkills) return;
    loadSkills().then(setSkills).catch(() => { /* backend may be down; health surfaces it */ });
  }, [loadSkills, setSkills]);

  if (skills.length === 0) return null;

  return (
    <div style={styles.panel} data-testid="skill-list">
      <div style={styles.header}>Skills</div>
      {skills.map((s) => (
        <label key={s.id} style={styles.row} data-testid={`skill-${s.id}`}>
          <input
            type="checkbox"
            checked={enabledSkillIds.includes(s.id)}
            onChange={() => toggleSkill(s.id)}
            aria-label={s.name}
          />
          <span>
            <strong>{s.name}</strong>
            <span style={styles.badge}>{s.scope}</span>
            <div style={styles.desc}>{s.description}</div>
          </span>
        </label>
      ))}
    </div>
  );
}
