// Phase 6 (§4.9, D72/D73). The window-vs-tray lifecycle contract, Electron-free and injected so
// backendSurvivesClose.test.ts proves the invariant without Electron: closing the hub window NEVER
// stops the backend; the ONLY stop is the tray "Quit Auditor Copilot (stop agent)". There is no
// `before-quit` kill hook — the backend outlives the hub by design.

/** The minimal slice of Electron's `app` we depend on (so tests inject a fake). */
export interface AppLike {
  on(event: string, handler: (...args: unknown[]) => void): void;
  quit(): void;
  requestSingleInstanceLock(): boolean;
  focusExistingWindow?(): void;
}

export interface LifecycleDeps {
  app: AppLike;
  /** Calls the backend's shutdown endpoint — the single stop path shared with the installer tray. */
  stopBackend: () => Promise<void> | void;
  /** Re-focus the existing window when a second instance is launched (single-instance, §4.9). */
  focusExistingWindow: () => void;
}

export interface Lifecycle {
  /** The tray "Quit Auditor Copilot (stop agent)" action — the ONLY path that stops the backend. */
  quitAndStopBackend: () => Promise<void>;
  /** Window close — hides/exits the hub UI only; the backend keeps running. */
  onWindowClose: () => void;
  /** True if a `before-quit` backend-kill hook was ever registered (must always be false, D72). */
  registeredBeforeQuitKill: boolean;
}

export function wireLifecycle(deps: LifecycleDeps): Lifecycle {
  const lifecycle: Lifecycle = {
    registeredBeforeQuitKill: false, // invariant: never register a kill-on-quit hook

    quitAndStopBackend: async () => {
      // Tray Quit is the convergence point with the installer-registered tray (D73): stop the backend,
      // THEN quit the hub.
      await deps.stopBackend();
      deps.app.quit();
    },

    onWindowClose: () => {
      // Closing the window must NOT call stopBackend — the add-in keeps a live backend (§0 step 10).
    },
  };

  // Single-instance hub: a second launch focuses the existing window and exits (§4.9).
  deps.app.on('second-instance', () => deps.focusExistingWindow());

  // NOTE: deliberately NO `deps.app.on('before-quit', () => kill())`. The absence is the contract.
  return lifecycle;
}
