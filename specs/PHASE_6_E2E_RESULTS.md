# Phase 6 — E2E Results & Checklist (Standalone Hub (Electron))

Manual end-to-end checklist for the §0 demo (`specs/PHASE_6_STANDALONE_HUB.md`). Run on Windows
desktop Excel **+ the hub** (T-691) and Mac desktop Excel **+ the hub** (T-692); rehearse live with a
real provider key (T-693). This is a **two-surface** phase: every run exercises the hub *and* the add-in
against **one backend process**. Boxes are unchecked until executed.

## Preconditions

- [x] Phase 1–5 backend + add-in green; `@auditorcopilot/shared` extracted and the **add-in jest suite passes unchanged** (T-601). *Verified by the automated suites above.*
- [ ] A built backend binary exists at `Hub:BackendBinPath` (dev publish dir); the add-in is built + sideloaded; the localhost HTTPS cert is trusted (assumed from a prior install — cert install is Phase 7).
- [ ] No backend running at the start of the cold-launch step (kill any tray instance) so the spawn path is exercised; for the warm-attach variant, leave the autostarted backend running.
- [ ] At least one engagement folder ready (`ClientX/` with a `ledger.csv` + `bank.csv`); the Phase 5 `lease-workpaper` skill available for the skill check.
- [ ] `/healthz` green once the backend is up; audit chain verifies (`VerifyChain()` true) before the run.

## Demo path (§0)

1. [ ] **Cold launch (spawn)** — with no backend running, open the hub → it finds no `{port,token}` file → **spawns the backend detached**, waits for the file, and renders the **three-pane workspace** in **dark mode** (§6.2.1).
2. [ ] **Engagement** — pick the engagement folder in the left pane → the left pane lists that engagement's **files** (index dots) and its **skills** as toggles; the global skill tier is still present.
3. [ ] **Add a file in the hub** — add `ledger.csv` via the hub's file manager → backend registers/indexes it → the status dot goes **green**.
4. [ ] **Shared session** — open Excel → the **add-in's** source-document list shows `ledger.csv` **immediately**, with no re-add (same backend session).
5. [ ] **Run in the hub** — type *"reconcile Q1 and propose fixes"* in the middle pane → live narration streams → the **right pane** fills with **diff cards** (the same components the add-in renders).
6. [ ] **Cross-surface run-lock** — while the hub run streams, start a run **in the add-in** → the add-in shows *"Agent busy — queued (position 1)"* (driven by `queueStatus`, no new backend code).
7. [ ] **Review in the hub, approve in Excel** — the hub disables approval with an **Approve in Excel** hint. Approve from the add-in while a run streams → Office.js stale-check/write succeeds, then a hash-chained `approved` row is appended.
8. [ ] **Keyboard-first** — `Ctrl/Cmd+K` opens the command palette → switch threads and jump to the audit log without the mouse.
9. [ ] **Responsive collapse** — narrow the window → side panes collapse to icon rails → below the breakpoint the hub falls back to the **single-column** add-in layout (`StatusBar → Chat → Diff cards`) from the **same components**.
10. [ ] **Backend outlives the hub** — close the hub window → the backend keeps running → the **add-in still works** end-to-end; tray **"Quit Auditor Copilot (stop agent)"** stops the backend → the add-in shows offline with a "start Auditor Copilot" hint.

## Automated coverage (CI, LLM mocked)

The deterministic guarantees below are covered by `dotnet test` + `npm test` (across `shared`/`addin`/`hub`
workspaces) and gate the build. **All Phase 1–5 suites must remain green.**

**Status (last run, this machine):** Backend **57** · Infrastructure **117** · Core **198** · add-in jest
**64 (10 suites)** · hub jest **42 (9 suites)** — all green. The hub jest suite reuses the add-in's
`node_modules` and mocks `electron` (no real Electron install needed); run it with
`cd src/addin && npx jest --config ../hub/jest.config.js`.

- [x] Shared extraction regression — the existing **add-in jest suite passes unchanged** after components moved to `@auditorcopilot/shared` (only import paths + jest/ts/vite config edited; **zero** assertion changes). `src/addin/src/__tests__/*` (10 suites, 64 tests) green; package purity (no Office.js/Electron/Node in `shared`) enforced by `tests/hub/sharedNoForbiddenImports.test.ts`.
- [x] Attach-or-spawn — attach when a healthy port/token file is present; **spawn detached** when absent/stale; second hub instance hits the single-instance lock and focuses the first. `tests/hub/attachOrSpawn.test.ts`.
- [x] Backend-survives-close — window close does **not** stop the backend (no `before-quit` kill hook is ever registered); tray **"Quit Auditor Copilot (stop agent)"** does. `tests/hub/backendSurvivesClose.test.ts`.
- [x] Electron security — `contextIsolation:true`, `nodeIntegration:false`, no remote module; preload exposes only the 3 whitelisted bridge methods (`readBackendInfo`/`pickFiles`/`onBackendState`); renderer data calls carry the session token (`Authorization: Bearer`). `tests/hub/electronSecurity.test.ts`.
- [x] Three-pane responsive — wide → three panes; medium → icon rails; narrow → the single-column add-in composition mounts the **same shared component instances** (shared `ChatPanel` + `DiffCardList`). `tests/hub/threePaneResponsive.test.tsx`.
- [x] Shared session — a backend `fileRegistered`/`indexingStatus` event updates **both** surfaces from the same shared store/SignalR client (co-mounted hub + a stand-in add-in list); the index dot goes green from the event. `tests/hub/sharedSession.test.tsx`.
- [x] Cross-surface run-lock — a `queueStatus` event renders *"queued (position 1)"* in the hub; drain clears it. Hub approval is deliberately disabled because only Excel can stale-check/write; the add-in approval endpoint remains lock-exempt. `tests/hub/crossSurfaceRunLock.test.tsx`.
- [x] Engagement switch — `PUT /api/engagements/active` re-points the per-engagement skill scan + RAG index sidecar; the **global** tier is unchanged; `engagementChanged` broadcast; switch during an active run rejected (`RUN_ACTIVE`); no re-embed. `tests/AuditorCopilot.Backend.Tests/EngagementSwitchTests.cs` (6 tests).
- [x] Audit-log viewer tolerance — rows with and without `skill_ids`/`skill_hash`/`run_mode`/`model_used` (old + new chains) render without crashing; chain-verified flag surfaced. `tests/hub/auditLogViewer.test.tsx`. Backed by `GET /api/audit/log` (read-only chain projection; no schema change).
- [x] Command palette — `Ctrl/Cmd+K` opens; filter + Enter runs the focused command (jump-to-audit-log); Escape closes. `tests/hub/commandPalette.test.tsx`.
- [ ] Offline in the hub — `llmStatus:false` → offline banner; file browse, DuckDB query, RAG retrieval still respond; reconnect clears the banner. *Wiring is in place — the hub `App` renders the P5 `OfflineBanner` and `src/hub/renderer/session.ts` handles `onLlmStatus`; the "local search still works while offline" leg is proven in the live rehearsal (T-693), not the mocked unit suite.*

## Sign-off

| Run | OS | Date | Result | Notes |
|-----|----|------|--------|-------|
| Automated (CI) | Win (this machine) | 2026-06-25 | ✅ green | Backend 57 · Infra 117 · Core 198 · add-in jest 64 · hub jest 42 |
| Live Electron smoke | Windows sandbox | 2026-08-12 | ✅ green | Real backend + Electron via Playwright: 3 panes, backend online, command palette; localhost HTTP test escape hatch used because sandbox TLS clients were unavailable |
| T-691 | Windows desktop Excel + hub | _pending_ | | §0 two-surface session; chain verified — **manual** (needs real Excel + Electron build) |
| T-692 | Mac desktop Excel + hub | _pending_ | | menu-bar tray / LaunchAgent / universal-binary spawn / native-path risk — **manual** |
| T-693 | Live provider (3×) | _pending_ | | key via API; hub run + add-in queue interplay; offline pull/restore — **manual** |
