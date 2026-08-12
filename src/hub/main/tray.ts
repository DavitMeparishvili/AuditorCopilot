// Phase 6 (§4.9, D73). The tray/menu-bar menu template, Electron-free so it can be asserted in tests.
// The "Quit Auditor Copilot (stop agent)" item is the convergence point with the installer-registered
// tray: both call the SAME backend shutdown. Window-close is separate (it never appears here).

export interface TrayMenuItem {
  label: string;
  click: () => void;
  enabled?: boolean;
}

export interface TrayMenuActions {
  showHub: () => void;
  quitAndStopBackend: () => Promise<void> | void;
}

/** The label is locked copy (§0 step 10 / §9.3) — surfaced identically by the installer tray. */
export const QUIT_LABEL = 'Quit Auditor Copilot (stop agent)';

export function buildTrayMenuTemplate(actions: TrayMenuActions): TrayMenuItem[] {
  return [
    { label: 'Open AuditorCopilot Hub', click: actions.showHub },
    { label: QUIT_LABEL, click: () => void actions.quitAndStopBackend() },
  ];
}
