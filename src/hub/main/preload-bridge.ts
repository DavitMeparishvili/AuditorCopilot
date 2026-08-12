// Phase 6 (§4.2, D79). The narrow contextBridge API, built by a pure function so electronSecurity.test.ts
// asserts EXACTLY the whitelisted methods are exposed (and nothing else). Everything else — chat, files,
// skills, models, commit, audit, engagements — goes over the token-authed localhost HTTP/WS straight
// from the renderer's shared api/client, identical to the add-in.

import type { BackendInfo } from './backend-bootstrap';

export type BackendStateEvent = 'attached' | 'spawned' | 'stopped';

/** The full surface exposed to the renderer as `window.acHub`. Keep this list MINIMAL (D79). */
export interface AcHubBridge {
  /** Main reads the {port,token} file the renderer can't reach (no Node in the page). */
  readBackendInfo: () => Promise<BackendInfo>;
  /** OS file dialog → absolute paths, for the file manager's machine-wide browse (§4.5). */
  pickFiles: () => Promise<string[]>;
  /** Subscribe to backend lifecycle transitions (spawned/attached/stopped). Returns an unsubscribe. */
  onBackendState: (cb: (state: BackendStateEvent) => void) => () => void;
}

/** The exact set of IPC channels — asserted by the security test as the whole bridge surface. */
export const BRIDGE_CHANNELS = {
  readBackendInfo: 'ac:readBackendInfo',
  pickFiles: 'ac:pickFiles',
  backendState: 'ac:backendState',
} as const;

export interface IpcRendererLike {
  invoke(channel: string, ...args: unknown[]): Promise<unknown>;
  on(channel: string, listener: (event: unknown, ...args: unknown[]) => void): void;
  removeListener(channel: string, listener: (...args: unknown[]) => void): void;
}

export function buildBridge(ipc: IpcRendererLike): AcHubBridge {
  return {
    readBackendInfo: () => ipc.invoke(BRIDGE_CHANNELS.readBackendInfo) as Promise<BackendInfo>,
    pickFiles: () => ipc.invoke(BRIDGE_CHANNELS.pickFiles) as Promise<string[]>,
    onBackendState: (cb) => {
      const listener = (_e: unknown, state: BackendStateEvent) => cb(state);
      ipc.on(BRIDGE_CHANNELS.backendState, listener as (event: unknown, ...args: unknown[]) => void);
      return () => ipc.removeListener(BRIDGE_CHANNELS.backendState, listener as (...args: unknown[]) => void);
    },
  };
}
