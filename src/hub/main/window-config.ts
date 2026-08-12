// Phase 6 (§4.2, D79). The hardened renderer configuration, kept as a plain object (no Electron import)
// so electronSecurity.test.ts can assert it directly. The renderer is treated like any web origin: it
// reaches the agent ONLY over the token-authed localhost API (like the add-in); its extra power
// (filesystem, spawn) lives in the main process behind the narrow preload bridge — never in the page.

export interface HardenedWebPreferences {
  contextIsolation: true;
  nodeIntegration: false;
  sandbox: boolean;
  webSecurity: true;
  // @electron/remote is intentionally absent — there is no `enableRemoteModule` here.
}

export const HARDENED_WEB_PREFERENCES: HardenedWebPreferences = {
  contextIsolation: true,
  nodeIntegration: false,
  sandbox: true,
  webSecurity: true,
};

export interface WindowOptions {
  width: number;
  height: number;
  minWidth: number;
  minHeight: number;
  backgroundColor: string; // dark-first (§6.2.1)
  webPreferences: HardenedWebPreferences & { preload: string };
}

export function createWindowOptions(preloadPath: string): WindowOptions {
  return {
    width: 1280,
    height: 820,
    minWidth: 420, // below this the three panes collapse to the single-column add-in layout (§4.8)
    minHeight: 480,
    backgroundColor: '#1B1A19',
    webPreferences: { ...HARDENED_WEB_PREFERENCES, preload: preloadPath },
  };
}
