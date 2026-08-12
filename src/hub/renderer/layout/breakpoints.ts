// Phase 6 (§4.8, D76). The responsive contract as a pure function so threePaneResponsive.test.tsx can
// assert it deterministically: wide → three panes; medium → side panes are icon rails; narrow → the
// single-column add-in stack (StatusBar → Chat → Diff cards) from the SAME shared components.
import { useEffect, useState } from 'react';

export type Breakpoint = 'wide' | 'medium' | 'narrow';

export const WIDE_MIN = 1024;
export const MEDIUM_MIN = 640; // below this we drop to the single-column add-in layout (§6.4)

export function getBreakpoint(width: number): Breakpoint {
  if (width >= WIDE_MIN) return 'wide';
  if (width >= MEDIUM_MIN) return 'medium';
  return 'narrow';
}

/** Live window width → breakpoint. `override` lets tests pin a width without a real resize. */
export function useBreakpoint(override?: number): Breakpoint {
  const [width, setWidth] = useState<number>(
    override ?? (typeof window !== 'undefined' ? window.innerWidth : WIDE_MIN),
  );
  useEffect(() => {
    if (override != null) { setWidth(override); return; }
    const onResize = () => setWidth(window.innerWidth);
    window.addEventListener('resize', onResize);
    onResize();
    return () => window.removeEventListener('resize', onResize);
  }, [override]);
  return getBreakpoint(width);
}
