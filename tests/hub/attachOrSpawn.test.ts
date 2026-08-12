// Phase 6 (§4.9, D72, T-611). Attach-or-spawn: attach when a healthy {port,token} file is present;
// spawn DETACHED when it is absent or stale; a second hub launch hits the single-instance lock and
// focuses the first. The contract is Electron-free, so this runs without a real backend or Electron.
import { attachOrSpawn, type BootstrapDeps, type BootstrapConfig, type BackendInfo } from '../../src/hub/main/backend-bootstrap';
import { wireLifecycle, type AppLike } from '../../src/hub/main/lifecycle';

const CONFIG: BootstrapConfig = { backendBinPath: '/bin/backend', healthTimeoutMs: 2000, spawnWaitMs: 15000 };
const HEALTHY: BackendInfo = { port: 47811, token: 'tok' };

function deps(over: Partial<BootstrapDeps>): BootstrapDeps {
  return {
    readPortTokenFile: async () => null,
    healthCheck: async () => false,
    spawnDetached: () => {},
    waitForPortTokenFile: async () => HEALTHY,
    ...over,
  };
}

describe('attachOrSpawn', () => {
  it('ATTACHES when a healthy port/token file is present (no spawn)', async () => {
    const spawnDetached = jest.fn();
    const result = await attachOrSpawn(
      deps({ readPortTokenFile: async () => HEALTHY, healthCheck: async () => true, spawnDetached }),
      CONFIG,
    );
    expect(result.state).toBe('attached');
    expect(result.info).toEqual(HEALTHY);
    expect(spawnDetached).not.toHaveBeenCalled();
  });

  it('SPAWNS detached when there is no port/token file', async () => {
    const spawnDetached = jest.fn();
    const waitForPortTokenFile = jest.fn(async () => HEALTHY);
    const result = await attachOrSpawn(
      deps({ readPortTokenFile: async () => null, spawnDetached, waitForPortTokenFile }),
      CONFIG,
    );
    expect(result.state).toBe('spawned');
    expect(spawnDetached).toHaveBeenCalledWith('/bin/backend');
    expect(waitForPortTokenFile).toHaveBeenCalledWith(15000);
  });

  it('SPAWNS fresh when the file is STALE (present but unhealthy)', async () => {
    const spawnDetached = jest.fn();
    const result = await attachOrSpawn(
      deps({ readPortTokenFile: async () => HEALTHY, healthCheck: async () => false, spawnDetached }),
      CONFIG,
    );
    expect(result.state).toBe('spawned');
    expect(spawnDetached).toHaveBeenCalledTimes(1);
  });
});

describe('single-instance hub (§4.9)', () => {
  it('a second instance focuses the existing window instead of spawning a second backend', () => {
    const handlers: Record<string, (...a: unknown[]) => void> = {};
    const app: AppLike = {
      on: (e, h) => { handlers[e] = h; },
      quit: jest.fn(),
      requestSingleInstanceLock: () => true,
    };
    const focusExistingWindow = jest.fn();
    wireLifecycle({ app, stopBackend: jest.fn(), focusExistingWindow });

    // Simulate the OS delivering a second-launch event.
    handlers['second-instance']?.();
    expect(focusExistingWindow).toHaveBeenCalledTimes(1);
  });
});
