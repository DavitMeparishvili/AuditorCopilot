// Phase 6 (§4.3, §4.8, §6.2.1, D70/D76). The three-pane workspace shell. Each pane *places* a §6.2 panel
// (no new function). Responsive collapse degrades to the add-in's single-column stack — rendered from the
// SAME shared component instances passed in as `middle`/`right` (StatusBar → Chat → Diff cards).
import React from 'react';
import { StatusBar } from '@auditorcopilot/shared';
import { dark, type ThemeTokens } from '@auditorcopilot/shared';
import { useBreakpoint, type Breakpoint } from './breakpoints';

export interface ThreePaneLayoutProps {
  left: React.ReactNode;
  middle: React.ReactNode; // the SAME node is reused at every breakpoint (component identity preserved)
  right: React.ReactNode;
  /** Test seam: pin a width without a real resize. */
  widthOverride?: number;
  theme?: ThemeTokens;
}

const rail = (t: ThemeTokens): React.CSSProperties => ({
  width: 44,
  background: t.surfaceAlt,
  borderRight: `1px solid ${t.border}`,
  display: 'flex',
  flexDirection: 'column',
  alignItems: 'center',
  paddingTop: 8,
  gap: 10,
  color: t.textMuted,
  fontSize: 18,
});

export function ThreePaneLayout({ left, middle, right, widthOverride, theme = dark }: ThreePaneLayoutProps) {
  const bp: Breakpoint = useBreakpoint(widthOverride);

  const root: React.CSSProperties = {
    display: 'flex',
    height: '100vh',
    overflow: 'hidden',
    background: theme.bg,
    color: theme.text,
    fontFamily: theme.sans,
  };

  // Narrow (below the add-in breakpoint): the single-column stack — StatusBar → Chat → Diff cards —
  // which IS the add-in's §6.4 layout, from the SAME shared components (D76).
  if (bp === 'narrow') {
    return (
      <div style={{ ...root, flexDirection: 'column' }} data-testid="layout-narrow" data-breakpoint="narrow">
        <StatusBar />
        <div style={{ flex: 1, display: 'flex', flexDirection: 'column', overflow: 'auto' }}>
          {middle}
          {right}
        </div>
      </div>
    );
  }

  // Medium: side panes collapse to icon rails (click to expand as overlays); middle stays full.
  if (bp === 'medium') {
    return (
      <div style={root} data-testid="layout-medium" data-breakpoint="medium">
        <div style={rail(theme)} data-testid="left-rail" title="Navigation">☰</div>
        <main style={{ flex: 1, display: 'flex', flexDirection: 'column', overflow: 'hidden' }}>
          <StatusBar />
          {middle}
        </main>
        <div style={rail(theme)} data-testid="right-rail" title="Proposals">▤</div>
      </div>
    );
  }

  // Wide: full three panes.
  return (
    <div style={root} data-testid="layout-wide" data-breakpoint="wide">
      <aside style={{ width: 280, borderRight: `1px solid ${theme.border}`, overflow: 'auto', background: theme.surface }} data-testid="left-pane">
        {left}
      </aside>
      <main style={{ flex: 1, display: 'flex', flexDirection: 'column', overflow: 'hidden' }} data-testid="middle-pane">
        <StatusBar />
        {middle}
      </main>
      <aside style={{ width: 360, borderLeft: `1px solid ${theme.border}`, overflow: 'auto', background: theme.surface }} data-testid="right-pane">
        {right}
      </aside>
    </div>
  );
}
