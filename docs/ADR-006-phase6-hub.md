# ADR-006 — Phase 6: the standalone Electron hub (in-task decisions)

**Status:** Accepted · **Date:** 2026-06-25 · **Phase:** 6 (`specs/PHASE_6_STANDALONE_HUB.md`)
**Context:** Phase 6 adds the second surface — a standalone Electron hub — over the *same* backend the
add-in already uses. No new math, no new agent capability, no new provider (D7B). This ADR records the
decisions made while executing the spec, and where the implementation deviated from or sharpened it.

---

## 1. Shared-component extraction without a fork (D71)

**Decision.** The surface-agnostic React moved to a sibling source package `@auditorcopilot/shared`
(`src/shared/`): `types`, the Zustand `store`, the SignalR client, the typed `api/client`, the design
`tokens`, and the components. Both surfaces import it **unchanged**.

**The Office.js seam.** Phase 5 left three components still coupled to Office.js (`ChatPanel` →
`captureSelection`; `DiffCard`/`ProposalList` → `approveWrite`/`jumpTo`). Rather than fork them, the
shared versions are **purely presentational with injected action callbacks** (`onApprove`/`onReject`/
`onJump`, `ChatActions`, `loadSkills`/`loadStatus`/`saveKey`). The add-in keeps **thin wrappers** in
`src/addin/src/taskpane/*` that inject the Office.js + commit logic; the hub disables approval
(`RightPane`) and an empty-selection stub (`MiddlePane`). This is why the add-in's existing jest suite
stays green with **zero assertion changes** — the wrappers preserve the exact `jest.mock('../office/excel')`
/ `jest.mock('../api/client')` seams (64 tests, 10 suites, unchanged).

**Module resolution (no monorepo tooling).** There is no workspace runner, so consumption is wired by
config, not a build: jest `moduleNameMapper` + `modulePaths`, tsconfig `paths`, and a vite `resolve.alias`.
The add-in's sibling-package deps (`react`/`zustand`/`@microsoft/signalr`) resolve from the add-in's own
`node_modules`. A CI guard (`tests/hub/sharedNoForbiddenImports.test.ts`) fails on any Office.js/Electron/
Node import inside `shared` — that purity is what makes the same tree render in both surfaces.

## 2. Attach-or-spawn, never kill-on-quit (D72/D73)

**Decision.** The hub reads the `{port,token}` file and **attaches** if a healthy backend answers
(`/healthz` within `Hub:HealthTimeoutMs`); otherwise it **spawns the backend detached** (`detached:true`,
`unref()`) and waits for the file (`Hub:SpawnWaitMs`). A **stale** file (backend died, file remains) fails
the probe and falls through to a fresh spawn. There is **no** `before-quit` kill hook — the backend
outlives the hub by design; the **only** stop is the tray **"Quit Auditor Copilot (stop agent)"**.

**Testability.** The lifecycle contract is **Electron-free and dependency-injected** (`backend-bootstrap.ts`,
`lifecycle.ts`, `tray.ts`, `window-config.ts`, `preload-bridge.ts`), so `attachOrSpawn.test.ts` /
`backendSurvivesClose.test.ts` prove it without a running backend or a real Electron. `main.ts` is the
single file wiring real Electron + Node to those contracts.

## 3. Electron security posture (D79)

`contextIsolation:true`, `nodeIntegration:false`, `sandbox:true`, `webSecurity:true`, no `@electron/remote`,
plus a renderer CSP that only allows `connect-src` to `https://127.0.0.1:*`/`wss://127.0.0.1:*`. The preload
exposes **exactly three** methods on `window.acHub` — `readBackendInfo`, `pickFiles`, `onBackendState`.
Everything else (chat, files, skills, models, commit, audit, engagements) goes over the **token-authed
localhost API** straight from the shared `api/client`, identical to the add-in.

## 4. Runtime engagement switch (D7A) — the only new backend surface

`IActiveEngagement` (Core seam) + `ActiveEngagementService` (Backend, owns the `engagements.json` registry)
+ `EngagementsController` (`GET`/`POST`/`PUT active`). A switch re-points every `IEngagementScopedResource`:
the `SkillRegistry`'s per-engagement scan dir (`{root}/skills`) and the RAG index sidecar
(`RagIndexRepointer` → `{root}/.audit_index.db`). The **global** tier is never touched; there is **no
re-embed** on switch (it points at the existing index). A switch is **rejected** (`RUN_ACTIVE`) while a run
holds the `RunLockService` lock — reusing the existing lock state, not new locking. `engagementChanged` is
broadcast so both surfaces refresh files/skills.

## 5. Hub-approve honest limit (§4.4/§6.10)

The hub has no Office.js and cannot perform the mandatory stale-check or write a workbook cell. The hub
may review and reject proposals, but approval is disabled with an **Approve in Excel** hint. Only the
add-in records `approved`, after its re-read and successful Office.js write. This prevents the audit chain
from claiming a value was written when it was not. Server-side workbook writing remains out of scope.

## 6. Deviations from the spec worth recording

- **Audit read endpoint.** §4.5 assumed "the existing audit API" could be read, but no read projection
  existed. Added a **read-only** `GET /api/audit/log` (+ `AuditStore.ReadRecent`) returning the chain
  projection with the Phase 5 fields. This is read-only and changes **no** schema or hash — consistent with
  "reads the existing audit API," and the minimal addition the audit-log viewer required.
- **`ISkillRegistry` registration.** The DI registration now resolves the concrete `SkillRegistry` (so it can
  also be injected as `IEngagementScopedResource`) and exposes it as `ISkillRegistry` — no behavior change;
  the Phase 5 `FakeSkillRegistry` is untouched.
- **Hub test harness.** To avoid a second heavy install (and a real Electron download), the hub jest suite
  **reuses the add-in's `node_modules`** (jest/ts-jest/jsdom/testing-library by absolute path), maps
  `@auditorcopilot/shared` to source, mocks `electron`, and runs **transpile-only**. The real coverage lives
  in the Electron-free contracts; `main.ts`/`preload.ts` are the thin, untested wiring.

## 7. Contract notes carried to Phase 7

See `specs/PHASE_6_STANDALONE_HUB.md` §10. In short: the installer registers the backend autostart and the
hub *attaches* (spawn is the fallback); the backend tray and the hub tray converge on **one** stop path;
`electron-builder.yml` is a stub here (Phase 7 fills universal `.dmg`/`.pkg` + `.exe`/`.msi`, signing,
`electron-updater`, and the per-platform backend binary the hub spawns); the engagement registry under
app-data is **user data** (preserve across updates); the shared library is the single UI source packaged
into both embeddings.
