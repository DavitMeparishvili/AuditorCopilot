// Phase 6 (§4.9, D72/D73). Attach-or-spawn, never kill-on-quit. This module is deliberately
// Electron-free and dependency-injected so the lifecycle contract is unit-tested without a running
// backend or a real Electron (attachOrSpawn.test.ts / backendSurvivesClose.test.ts). main.ts wires
// these to Node's fs/http/child_process.

export interface BackendInfo {
  port: number;
  token: string;
  /** Explicit local test escape hatch; production sessions always use HTTPS. */
  protocol?: 'http' | 'https';
}

export interface BootstrapDeps {
  /** Read + parse the {port,token} file the backend writes. Returns null if absent/unparseable. */
  readPortTokenFile: () => Promise<BackendInfo | null>;
  /** GET /healthz with the token; true if a healthy backend answers within the timeout. */
  healthCheck: (info: BackendInfo, timeoutMs: number) => Promise<boolean>;
  /** Spawn the backend DETACHED and unref it (so it outlives the hub). Must not block. */
  spawnDetached: (backendBinPath: string) => void;
  /** Poll for the {port,token} file after a spawn, up to waitMs. Resolves the info or throws. */
  waitForPortTokenFile: (waitMs: number) => Promise<BackendInfo>;
}

export interface BootstrapConfig {
  backendBinPath: string;
  healthTimeoutMs: number; // Hub:HealthTimeoutMs (default 2000)
  spawnWaitMs: number;     // Hub:SpawnWaitMs   (default 15000)
}

export type BackendState = 'attached' | 'spawned';

export interface BootstrapResult {
  info: BackendInfo;
  state: BackendState;
}

/**
 * The §9.3 sketch, made testable. Read the file; if a healthy backend answers, ATTACH. Otherwise
 * SPAWN the backend detached, wait for the file it writes, and connect. There is no kill — the backend
 * owns its own lifecycle (D73). A stale port/token file (backend died, file remains) fails the health
 * probe and falls through to a fresh spawn (§9 risk row).
 */
export async function attachOrSpawn(deps: BootstrapDeps, config: BootstrapConfig): Promise<BootstrapResult> {
  const existing = await deps.readPortTokenFile();
  if (existing && (await deps.healthCheck(existing, config.healthTimeoutMs))) {
    return { info: existing, state: 'attached' };
  }

  // No backend (or a stale file) → spawn detached and wait for the freshly written file.
  deps.spawnDetached(config.backendBinPath);
  const info = await deps.waitForPortTokenFile(config.spawnWaitMs);
  return { info, state: 'spawned' };
}
