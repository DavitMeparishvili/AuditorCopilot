# AuditorCopilot Hub (Phase 6)

The standalone **Electron hub** — the second surface. It drives the *same* agent over the *same* backend
the Excel add-in uses, in a three-pane agentic workspace (left nav/context · middle agent-chat · right
diff/proposal review) in the locked dark-mode-first aesthetic. It reuses `@auditorcopilot/shared`
**unchanged** (D71): the middle pane's chat and the right pane's diff cards are *literally the same React
components* the add-in renders.

> Packaging (signed installers, auto-update, the bundled backend binary) is **Phase 7**. Phase 6 runs the
> hub from a dev build.

## Architecture

```
src/hub/
  main/                      ← Electron main process (the only place that touches real Electron/Node)
    main.ts                  ← wires the contracts below to Electron + Node
    backend-bootstrap.ts     ← attach-or-spawn (Electron-free, injected — unit-tested)
    lifecycle.ts             ← window-close vs. tray-quit contract (Electron-free)
    tray.ts                  ← "Quit Auditor Copilot (stop agent)" menu template (Electron-free)
    window-config.ts         ← hardened BrowserWindow webPreferences (Electron-free)
    preload-bridge.ts        ← the narrow contextBridge API builder (Electron-free)
    preload.ts               ← exposes the bridge on window.acHub
  renderer/                  ← hardened Chromium renderer (shared React, no Node)
    App.tsx · layout/ · panels/ · session.ts
```

The **renderer is a hardened web origin** (`contextIsolation:true`, `nodeIntegration:false`, no remote
module). It reaches the agent ONLY over the token-authed localhost API (identical to the add-in). Its extra
power — filesystem browse, OS file picker, spawn — lives in the **main** process behind a three-method
preload bridge (`readBackendInfo`, `pickFiles`, `onBackendState`).

## Attach-or-spawn lifecycle (§9.3, D72/D73)

On launch the hub reads the `{port, token}` file and **attaches** if a healthy backend answers `/healthz`;
otherwise it **spawns the backend detached** (`detached:true`, `unref()`) and waits for the file. There is
**no kill-on-quit** — the backend outlives the hub by design. The **only** stop is the tray
**"Quit Auditor Copilot (stop agent)"**, which converges with the installer-registered tray on one backend
shutdown. Closing the hub window leaves the backend serving the add-in.

Config (env in dev; Phase 7's installer sets these): `AC_PORT_TOKEN_FILE`, `AC_BACKEND_BIN`,
`AC_HEALTH_TIMEOUT_MS` (default 2000), `AC_SPAWN_WAIT_MS` (default 15000). Backend side:
`Engagements:RegistryPath` (defaults to `%LOCALAPPDATA%/AuditorCopilot/engagements.json`).
`AUDITORCOPILOT_ALLOW_INSECURE_HTTP=1` is an explicit localhost-only test escape hatch for locked-down
CI sandboxes that cannot establish TLS; it is off by default and must not be set in packaged builds.

## Two-surface workflow (the §0 demo)

1. **Cold launch** → hub spawns the backend detached, renders the three-pane workspace in dark mode.
2. **Pick an engagement folder** → left pane lists its files + skills; the global skill tier persists.
3. **Add a file** in the hub → backend indexes it → status dot goes green.
4. **Open Excel** → the add-in shows that file immediately — one session, not a sync.
5. **Run in the hub** → narration streams in the middle pane; diff cards fill the right pane.
6. **Start a run in the add-in** while the hub streams → add-in shows *"queued (position 1)"* (the P5
   backend-central run-lock, observed cross-surface — no new backend code).
7. **Review in the hub, approve in Excel** while a run streams. The hub has no Office.js, so it disables
   approval with an **Approve in Excel** hint. The add-in stale-checks and writes the cell before it records
   the hash-chained `approved` decision.
8. **`Ctrl/Cmd+K`** → command palette (switch threads, jump to audit log, toggle skill, switch preset).
9. **Narrow the window** → side panes collapse to icon rails, then to the single-column add-in layout —
   the same shared components.
10. **Close the hub window** → backend keeps running → the add-in still works. Tray **Quit** stops it.

## Running the hub (dev)

```bash
# 1. Backend (writes %LOCALAPPDATA%\AuditorCopilot\session.json, serves the add-in on :47810)
dotnet run --project src/backend/AuditorCopilot.Backend      # uses the Development engagement root

# 2. Add-in (optional, for the full two-surface session) — build + sideload the manifest in Excel
cd src/addin && npm install && npm run build

# 3. Hub
cd src/hub
npm install            # pulls Electron, Vite, TypeScript
npm run build          # tsc main + bundled sandbox preload → dist/main; Vite → dist/renderer
npm start              # electron . → attaches to the running backend (or spawns one)
```

`npm run build` compiles the main process, bundles the sandboxed preload into one CommonJS file with
esbuild, and bundles the renderer with Vite; `package.json` `main` points at `dist/main/main.js`. On
launch the hub reads the session file and **attaches**; if no backend is running it **spawns** one
detached (`Hub:BackendBinPath` / `AC_BACKEND_BIN`). Packaging into signed installers is Phase 7.

## Tests

The hub suite is **Electron-free and dependency-injected**, so it runs without a real Electron install: it
reuses the add-in's `node_modules` and mocks `electron`.

```bash
cd src/hub && npm test
npm run test:e2e       # requires a running backend and its session file
```

Coverage: attach-or-spawn, backend-survives-close, Electron security, three-pane responsive collapse,
shared session, cross-surface run-lock, audit-log tolerance, command palette, and shared-package import
purity. The engagement-switch backend contract is covered by
`tests/AuditorCopilot.Backend.Tests/EngagementSwitchTests.cs`. See `specs/PHASE_6_E2E_RESULTS.md`.
