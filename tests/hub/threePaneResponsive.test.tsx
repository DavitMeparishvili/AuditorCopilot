// Phase 6 (§4.8, §6.4, D76, T-622). Responsive collapse: wide → three panes; medium → side panes are
// icon rails; narrow → the single-column add-in stack (StatusBar → Chat → Diff cards) from the SAME
// shared component instances. The breakpoint contract is also asserted as a pure function.
import React from 'react';
import { render } from '@testing-library/react';
import { getBreakpoint } from '../../src/hub/renderer/layout/breakpoints';
import { ThreePaneLayout } from '../../src/hub/renderer/layout/ThreePaneLayout';
import { MiddlePane } from '../../src/hub/renderer/layout/MiddlePane';
import { RightPane } from '../../src/hub/renderer/layout/RightPane';
import { useStore } from '../../src/shared/state/store';
import type { Proposal } from '../../src/shared/types';

const PROPOSAL: Proposal = {
  proposalId: 'p1', runId: 'r1', action: 'update_cell',
  target: { workbook: 'WP', sheet: 'Recon', cell: 'D45' }, valueKind: 'value',
  oldValue: '5000', newValue: '4500', reasoning: 'bank shows 4500', citations: [],
};

beforeEach(() => {
  useStore.getState().resetRun();
  useStore.getState().setProposals([PROPOSAL]); // so the shared DiffCardList renders in both layouts
});

describe('getBreakpoint (pure)', () => {
  it('maps width → wide / medium / narrow at the locked thresholds', () => {
    expect(getBreakpoint(1280)).toBe('wide');
    expect(getBreakpoint(1024)).toBe('wide');
    expect(getBreakpoint(800)).toBe('medium');
    expect(getBreakpoint(640)).toBe('medium');
    expect(getBreakpoint(500)).toBe('narrow');
  });
});

describe('ThreePaneLayout responsive collapse', () => {
  // The SAME element references are passed at every width — component identity is preserved (D76).
  const middle = <MiddlePane />;
  const right = <RightPane />;

  it('wide → three panes (left/middle/right)', () => {
    const { getByTestId } = render(<ThreePaneLayout widthOverride={1280} left={<div>L</div>} middle={middle} right={right} />);
    expect(getByTestId('layout-wide')).not.toBeNull();
    expect(getByTestId('left-pane')).not.toBeNull();
    expect(getByTestId('right-pane')).not.toBeNull();
  });

  it('medium → side panes collapse to icon rails', () => {
    const { getByTestId } = render(<ThreePaneLayout widthOverride={800} left={<div>L</div>} middle={middle} right={right} />);
    expect(getByTestId('layout-medium')).not.toBeNull();
    expect(getByTestId('left-rail')).not.toBeNull();
    expect(getByTestId('right-rail')).not.toBeNull();
  });

  it('narrow → single-column add-in layout mounting the SAME shared ChatPanel + DiffCardList', () => {
    const { getByTestId } = render(<ThreePaneLayout widthOverride={420} left={<div>L</div>} middle={middle} right={right} />);
    expect(getByTestId('layout-narrow')).not.toBeNull();
    // The shared ChatPanel (its prompt input) and the shared DiffCardList (a diff card) are present —
    // i.e. the single-column stack is rendered from the same shared components the add-in uses (§6.4).
    expect(getByTestId('prompt-input')).not.toBeNull();
    expect(getByTestId('diff-card-p1')).not.toBeNull();
  });
});
