/**
 * Phase 6 (§6.2.1, D70) — locked dark-mode-first design tokens. Color is reserved for **meaning**
 * (red struck-through old / green new in diffs, gray/yellow/green index dots, busy/offline state dots);
 * monospace for code/SQL/diffs, clean sans for prose; quiet, dense, minimal borders. A light theme is
 * available. These tokens are surface-agnostic — they carry no Office.js / Electron / Node import, so
 * the same component tree renders in the add-in (single column) and the hub (three panes).
 */

export interface ThemeTokens {
  name: 'dark' | 'light';
  bg: string;          // app background
  surface: string;     // panel / card background
  surfaceAlt: string;  // secondary surface (rails, status bar)
  border: string;
  text: string;
  textMuted: string;
  accent: string;      // interactive / focus
  // Meaning colors (shared across themes — diffs/dots must read the same in both)
  diffOldBg: string;
  diffOldFg: string;
  diffNewBg: string;
  diffNewFg: string;
  ok: string;          // green dot / configured
  warn: string;        // yellow dot / partial
  bad: string;         // red dot / offline / reject
  mono: string;        // monospace stack for code/SQL/diffs
  sans: string;        // prose stack
}

export const dark: ThemeTokens = {
  name: 'dark',
  bg: '#1B1A19',
  surface: '#252423',
  surfaceAlt: '#2D2C2B',
  border: '#3B3A39',
  text: '#F3F2F1',
  textMuted: '#A19F9D',
  accent: '#4CA6FF',
  diffOldBg: '#3A2326',
  diffOldFg: '#F1707B',
  diffNewBg: '#1E3325',
  diffNewFg: '#6CCB7A',
  ok: '#6CCB7A',
  warn: '#E8C26B',
  bad: '#F1707B',
  mono: "'Cascadia Code', Consolas, 'Courier New', monospace",
  sans: "'Segoe UI', system-ui, -apple-system, sans-serif",
};

export const light: ThemeTokens = {
  name: 'light',
  bg: '#FAF9F8',
  surface: '#FFFFFF',
  surfaceAlt: '#F3F2F1',
  border: '#EDEBE9',
  text: '#201F1E',
  textMuted: '#605E5C',
  accent: '#0078D4',
  diffOldBg: '#FDE7E9',
  diffOldFg: '#A4262C',
  diffNewBg: '#DFF6DD',
  diffNewFg: '#107C10',
  ok: '#107C10',
  warn: '#E8A200',
  bad: '#D83B01',
  mono: "Consolas, 'Cascadia Code', 'Courier New', monospace",
  sans: "'Segoe UI', system-ui, -apple-system, sans-serif",
};

export const themes = { dark, light };
export const defaultTheme = dark;
