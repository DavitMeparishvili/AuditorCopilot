// Phase 6 (§4.9, D72/D73/D79). The Electron main process: the ONLY file wiring real Electron + Node to
// the Electron-free contracts (attachOrSpawn, wireLifecycle, buildTrayMenuTemplate, createWindowOptions).
// Attach-or-spawn on ready; single-instance; tray "Quit" is the only stop; NO before-quit kill.
import { app, BrowserWindow, Menu, Tray, dialog, ipcMain, nativeImage } from 'electron';
import { spawn } from 'node:child_process';
import { readFile, access } from 'node:fs/promises';
import path from 'node:path';
import http from 'node:http';
import https from 'node:https';

import { attachOrSpawn, type BackendInfo, type BootstrapDeps, type BootstrapConfig } from './backend-bootstrap';
import { wireLifecycle } from './lifecycle';
import { buildTrayMenuTemplate } from './tray';
import { createWindowOptions } from './window-config';
import { BRIDGE_CHANNELS, type BackendStateEvent } from './preload-bridge';

// Test/portable installs may not be allowed to write Electron's default roaming-profile directory.
// Set this before the single-instance lock because Chromium stores that lock under userData.
if (process.env.AC_USER_DATA_DIR) {
  app.setPath('userData', path.resolve(process.env.AC_USER_DATA_DIR));
}

// ── Config (§4.11). In dev these come from env / sane defaults; Phase 7's installer sets them. ──
// The session file MUST match where the backend's SessionTokenService writes it:
// %LOCALAPPDATA%\AuditorCopilot\session.json on Windows (LocalApplicationData), the *nix analogue otherwise.
function localAppDataDir(): string {
  if (process.platform === 'win32') return process.env.LOCALAPPDATA ?? path.join(app.getPath('home'), 'AppData', 'Local');
  if (process.platform === 'darwin') return path.join(app.getPath('home'), '.local', 'share');
  return process.env.XDG_DATA_HOME ?? path.join(app.getPath('home'), '.local', 'share');
}
const PORT_TOKEN_FILE = process.env.AC_PORT_TOKEN_FILE
  ?? path.join(localAppDataDir(), 'AuditorCopilot', 'session.json');
const BACKEND_PROTOCOL = process.env.AUDITORCOPILOT_ALLOW_INSECURE_HTTP === '1' ? 'http' : 'https';
const CONFIG: BootstrapConfig = {
  // __dirname is dist/main at runtime → the backend project lives three levels up under src/backend.
  backendBinPath: process.env.AC_BACKEND_BIN
    ?? path.resolve(__dirname, '../../../backend/AuditorCopilot.Backend/AuditorCopilot.Backend.csproj'),
  healthTimeoutMs: Number(process.env.AC_HEALTH_TIMEOUT_MS ?? 2000),
  spawnWaitMs: Number(process.env.AC_SPAWN_WAIT_MS ?? 15000),
};

let mainWindow: BrowserWindow | null = null;
let tray: Tray | null = null;
let backendInfo: BackendInfo | null = null;

// ── Node implementations of the injected bootstrap deps (§4.9 sketch). ──
const deps: BootstrapDeps = {
  readPortTokenFile: async () => {
    try {
      const raw = await readFile(PORT_TOKEN_FILE, 'utf8');
      const j = JSON.parse(raw) as { port?: number; token?: string };
      return j.port && j.token ? { port: j.port, token: j.token, protocol: BACKEND_PROTOCOL } : null;
    } catch {
      return null;
    }
  },
  healthCheck: (info, timeoutMs) =>
    new Promise<boolean>((resolve) => {
      const client = info.protocol === 'http' ? http : https;
      const req = client.request(
        { host: '127.0.0.1', port: info.port, path: '/healthz', method: 'GET', rejectUnauthorized: false,
          headers: { Authorization: `Bearer ${info.token}` }, timeout: timeoutMs },
        (res) => { res.resume(); resolve((res.statusCode ?? 500) < 500); },
      );
      req.on('timeout', () => { req.destroy(); resolve(false); });
      req.on('error', () => resolve(false));
      req.end();
    }),
  spawnDetached: (bin) => {
    const child = spawn(bin.endsWith('.dll') || bin.endsWith('.csproj') ? 'dotnet' : bin,
      bin.endsWith('.dll') || bin.endsWith('.csproj') ? ['run', '--project', bin] : [],
      { detached: true, stdio: 'ignore' });
    child.unref(); // the backend outlives the hub (D72)
  },
  waitForPortTokenFile: async (waitMs) => {
    const deadline = Date.now() + waitMs;
    for (;;) {
      const info = await deps.readPortTokenFile();
      if (info && (await deps.healthCheck(info, CONFIG.healthTimeoutMs))) return info;
      if (Date.now() > deadline) throw new Error('AC_BACKEND_START_TIMEOUT');
      await new Promise((r) => setTimeout(r, 300));
    }
  },
};

async function stopBackend(): Promise<void> {
  if (!backendInfo) return;
  await new Promise<void>((resolve) => {
    const client = backendInfo!.protocol === 'http' ? http : https;
    const req = client.request(
      { host: '127.0.0.1', port: backendInfo!.port, path: '/api/shutdown', method: 'POST',
        rejectUnauthorized: false, headers: { Authorization: `Bearer ${backendInfo!.token}` }, timeout: 2000 },
      (res) => { res.resume(); resolve(); });
    req.on('error', () => resolve());
    req.on('timeout', () => { req.destroy(); resolve(); });
    req.end();
  });
  broadcastBackendState('stopped');
}

function broadcastBackendState(state: BackendStateEvent) {
  mainWindow?.webContents.send(BRIDGE_CHANNELS.backendState, state);
}

function createWindow(info: BackendInfo) {
  const preload = path.join(__dirname, 'preload.js');
  mainWindow = new BrowserWindow(createWindowOptions(preload) as Electron.BrowserWindowConstructorOptions);
  // The renderer reads {port,token} via the bridge, then talks to the backend over the token-authed API.
  backendInfo = info;
  mainWindow.loadFile(path.join(__dirname, '../renderer/index.html'));
  mainWindow.on('closed', () => { mainWindow = null; });
}

/** Bring the hub back from its tray-only state. A second launch is also the user's explicit
 * "show the hub" action, so recreate a window when the previous one was closed. */
function showOrCreateWindow() {
  if (mainWindow) {
    if (mainWindow.isMinimized()) mainWindow.restore();
    mainWindow.show();
    mainWindow.focus();
  } else if (backendInfo) {
    createWindow(backendInfo);
  }
}

const lifecycle = wireLifecycle({
  app,
  stopBackend,
  focusExistingWindow: showOrCreateWindow,
});

function createTray() {
  tray = new Tray(nativeImage.createEmpty());
  tray.setToolTip('AuditorCopilot');
  tray.setContextMenu(Menu.buildFromTemplate(buildTrayMenuTemplate({
    showHub: showOrCreateWindow,
    quitAndStopBackend: lifecycle.quitAndStopBackend,
  })));
}

// ── IPC handlers behind the narrow bridge (§4.2). ──
ipcMain.handle(BRIDGE_CHANNELS.readBackendInfo, () => backendInfo);
ipcMain.handle(BRIDGE_CHANNELS.pickFiles, async () => {
  const r = await dialog.showOpenDialog({ properties: ['openFile', 'multiSelections'] });
  return r.canceled ? [] : r.filePaths;
});

// The backend serves the token-authed API over HTTPS with a locally-generated dev/self-signed cert
// (issued for `localhost`, not `127.0.0.1`). The renderer runs with webSecurity on, so Chromium would
// reject that cert and every fetch — health, files, engagements, audit — fails, leaving both status
// dots red. Trust the cert for OUR localhost backend host+port ONLY; everything else verifies normally.
app.on('certificate-error', (event, _webContents, url, _error, _certificate, callback) => {
  try {
    const u = new URL(url);
    const isLocalBackend =
      (u.hostname === '127.0.0.1' || u.hostname === 'localhost') &&
      backendInfo != null && u.port === String(backendInfo.port);
    if (isLocalBackend) {
      event.preventDefault();
      callback(true);
      return;
    }
  } catch {
    /* malformed url → fall through to default verification */
  }
  callback(false);
});

// ── Single-instance + ready (§4.9). ──
if (!app.requestSingleInstanceLock()) {
  app.quit(); // a second launch focuses the first via the 'second-instance' handler wired in lifecycle
} else {
  app.whenReady().then(async () => {
    const result = await attachOrSpawn(deps, CONFIG);
    createWindow(result.info);
    createTray();
    broadcastBackendState(result.state);
  });
}

// Keep running with no windows on macOS (menu-bar app); the backend is untouched either way.
app.on('window-all-closed', () => { /* deliberately no quit — the tray owns the lifecycle (D73) */ });

export { CONFIG, PORT_TOKEN_FILE };
