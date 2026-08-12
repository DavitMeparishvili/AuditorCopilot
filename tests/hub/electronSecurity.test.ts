// Phase 6 (§4.2, D79, T-602). The Electron renderer is hardened and reaches the agent only over the
// token-authed localhost API: contextIsolation on, nodeIntegration off, no remote module; the preload
// exposes ONLY the whitelisted bridge methods; data calls carry the session token.
import { HARDENED_WEB_PREFERENCES, createWindowOptions } from '../../src/hub/main/window-config';
import { buildBridge, BRIDGE_CHANNELS, type IpcRendererLike } from '../../src/hub/main/preload-bridge';
import { getSkills } from '../../src/shared/api/client';

describe('Electron renderer hardening', () => {
  it('uses the hardened webPreferences (contextIsolation on, nodeIntegration off, no remote)', () => {
    expect(HARDENED_WEB_PREFERENCES.contextIsolation).toBe(true);
    expect(HARDENED_WEB_PREFERENCES.nodeIntegration).toBe(false);
    expect(HARDENED_WEB_PREFERENCES.webSecurity).toBe(true);
    // No remote module knob exists on the object at all.
    expect('enableRemoteModule' in HARDENED_WEB_PREFERENCES).toBe(false);

    const opts = createWindowOptions('/path/preload.js');
    expect(opts.webPreferences.contextIsolation).toBe(true);
    expect(opts.webPreferences.nodeIntegration).toBe(false);
    expect(opts.webPreferences.preload).toBe('/path/preload.js');
  });

  it('the preload bridge exposes ONLY the whitelisted methods (nothing else)', () => {
    const ipc: IpcRendererLike = { invoke: jest.fn(async () => null), on: jest.fn(), removeListener: jest.fn() };
    const bridge = buildBridge(ipc);
    expect(Object.keys(bridge).sort()).toEqual(['onBackendState', 'pickFiles', 'readBackendInfo']);
    // No chat/files/commit/audit on the bridge — those go over the API, not IPC.
    expect((bridge as Record<string, unknown>).postChat).toBeUndefined();
    expect((bridge as Record<string, unknown>).postCommit).toBeUndefined();
  });

  it('bridge methods invoke only the three whitelisted IPC channels', async () => {
    const invoke = jest.fn(async () => ({ port: 1, token: 't' }));
    const ipc: IpcRendererLike = { invoke, on: jest.fn(), removeListener: jest.fn() };
    const bridge = buildBridge(ipc);
    await bridge.readBackendInfo();
    await bridge.pickFiles();
    expect(invoke).toHaveBeenCalledWith(BRIDGE_CHANNELS.readBackendInfo);
    expect(invoke).toHaveBeenCalledWith(BRIDGE_CHANNELS.pickFiles);
  });

  it('renderer data calls carry the session token (Authorization: Bearer)', async () => {
    (window as unknown as { __AC_BOOTSTRAP__: unknown }).__AC_BOOTSTRAP__ = {
      token: 'sess-token-xyz',
      apiBase: 'https://127.0.0.1:47811',
    };
    const fetchMock = jest.fn(async () => ({ ok: true, json: async () => ({ skills: [] }) })) as unknown as typeof fetch;
    global.fetch = fetchMock;

    await getSkills();

    const [, init] = (fetchMock as jest.Mock).mock.calls[0];
    expect((init.headers as Record<string, string>).Authorization).toBe('Bearer sess-token-xyz');
  });
});
