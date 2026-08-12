# Phase 6 Spec — Standalone Hub (Electron)

> Executable specification for **Phase 6** of `TECHNICAL_DESIGN.md` (v0.3.2, §13 Phase 6).
> Five phases of backend + add-in have proven the model: Propose→Diff→Commit, the three verticals,
> and the Phase 5 cross-cutting product layer all run inside the single Excel task pane. Phase 6 adds
> the **second surface** — a standalone **Electron hub** that runs *outside* Excel, manages engagements
> and files across the whole machine, and drives the same agent in a **three-pane agentic workspace**
> (§6.2.1). It deliberately ships **last** among the v1 build phases: the add-in proved the model, so the
> hub **reuses ~80% of its React components unchanged** rather than re-implementing them. Phase 6 adds
> **no new math and no new agent capability** — it is a new shell + a lifecycle contract (the backend
> outlives the hub) + the cross-surface shared session. Everything here exists to make one thing true:
> the auditor moves fluidly between hub and add-in over **one running backend**, never losing context.

**Parent design:** `../TECHNICAL_DESIGN.md` — §5.2 (why a hub), §6.2 (hub panels + code-sharing), §6.2.1 (three-pane layout, locked aesthetic), §6.4 (add-in = single-column reduction), §9.3 (backend lifecycle: attach-or-spawn, outlives hub, tray quit), §9.5 (fixed port / single-instance lock), §16.1 (one active run per session, cross-surface), §16.2 (offline indicator), §13 Phase 6
**Predecessor spec:** `PHASE_5_CROSS_CUTTING.md` — all Phase 5 DoD items must be green before starting here. See Phase 5 **§10 "Contract notes for Phase 6"** — every hook called out there (add-in-agnostic shared components, backend-central run-lock queue D69, `llmStatus` broadcast D6A, engagement-scoped skills, per-request preset switching D60, machine-local key custody D67, audit entries carrying `skill_ids`/`skill_hash`/`run_mode`, system prompt v6) is consumed by this phase.
**Status:** Implementation complete; Windows/Mac two-surface and live-provider sign-off pending (T-691–T-694)
**Date:** 2026-06-25

---

## 0. The demo that defines "done"

A single session across both surfaces, **one backend process**, no context loss — the §13 Phase 6 DoD made concrete:

1. **Cold launch (spawn)** — on a machine with **no backend running**, the auditor opens the hub. The hub reads no `{port, token}` file, so it **spawns the backend detached**, waits for the port/token file, and renders the **three-pane workspace** (left navigation/context · middle agent-chat · right diff/proposal review) in the locked **dark-mode-first** aesthetic (§6.2.1).
2. **Engagement** — the auditor picks an engagement folder (`M:\Audits\ClientX\`) in the left pane. The left pane now lists that engagement's **files** (with gray/yellow/green index dots) and its **skills** as toggles; the global skill tier persists across the switch.
3. **Add a file in the hub** — the auditor adds `ledger.csv` via the hub's file manager → the backend registers/indexes it → the status dot goes green.
4. **Shared session** — the auditor opens Excel; the **add-in's** source-document list shows `ledger.csv` **immediately**, without re-adding it — both surfaces are clients of the same backend + SignalR hub (§5.2).
5. **Run in the hub** — in the middle pane the auditor types *"reconcile Q1 and propose fixes"*. Live narration streams (*"Reading ledger… Running SQL… Found 3 discrepancies…"*); the **right pane** fills with **diff cards** — *literally the same React components* the add-in renders (§6.2.1).
6. **Cross-surface run-lock** — while the hub's run is still streaming, the auditor starts a run **in the add-in**. The add-in shows *"Agent busy — queued (position 1)"* driven by the backend-central run-lock (§16.1, D69) over SignalR — no new backend code, just a second observer.
7. **Review in the hub, approve in Excel** — the hub renders the diff card but disables approval because it cannot stale-check or write the workbook. The auditor approves from the add-in while a run streams; Office.js writes first, then a hash-chained `approved` row is appended.
8. **Keyboard-first** — `Ctrl/Cmd+K` opens the command palette; the auditor switches threads and jumps to the audit log without the mouse.
9. **Responsive collapse** — the auditor narrows the window: side panes collapse to icon rails, then below the breakpoint the hub falls back to the **single-column** stack — which *is* the add-in's layout (StatusBar → Chat → Diff cards), rendered from the **same components** (§6.2.1 / §6.4).
10. **Backend outlives the hub** — the auditor **closes the hub window** → the backend keeps running → the **add-in still works** end-to-end. The tray/menu-bar **"Quit Auditor Copilot (stop agent)"** stops the backend; the add-in then shows its offline state with a "start Auditor Copilot" hint (§9.3).

Everything in this spec exists to make that single two-surface session true, testable, and not a prototype.

---

## 1. Scope

### 1.1 In scope (Phase 6)

| Area | Deliverable |
|---|---|
| Shared component library | Extract the ~80% add-in/hub-common React (chat panel, diff cards, skill toggles, model switcher, mode toggle, offline banner, key settings, status dots) into a **shared package** consumed by both surfaces **unchanged** (§6.2) — a mechanical move that keeps the add-in jest suite green |
| Electron hub shell | Electron app wrapping the shared React codebase: hardened renderer (context isolation, no `nodeIntegration`), main-process filesystem access, a renderer↔backend client identical in shape to the add-in's |
| Three-pane workspace | Left (navigation/context) · middle (agent-chat) · right (diff/proposal review) layout (§6.2.1) in the locked dark-mode-first agentic aesthetic; light theme; monospace for code/SQL/diffs |
| Hub-only panels | **Engagement/project manager** (create/point-at-folder/switch active engagement, per-engagement materiality + active skills), **file manager** (browse the machine, add source docs, index-status dots), **threads/history** list (resumable runs), **audit-log viewer** (read-only chronological), `Automations` entry rendered **disabled** (Release-2 placeholder, §6.9) |
| Backend lifecycle (hub side) | **Attach-or-spawn** (§9.3): read `{port, token}` file and attach if healthy; **spawn detached** if not; **never kill-on-quit**; single-instance hub |
| Backend survives hub close | Verify the **installer-registered backend autostart** + tray/menu-bar **"Quit"** end-to-end *with* the hub: close hub → backend serves the add-in; tray Quit stops it |
| Shared session | Hub + add-in on the same backend + SignalR hub; files/skills/proposals/session state shared live; the hub holds **no state-of-record** the backend doesn't own |
| Cross-surface run-lock | Render the backend-central queue (D69) in the hub: a run in either surface enqueues the other; both observe `queueStatus` + `llmStatus` over SignalR — **no backend change** |
| Active-engagement switch | Minimal backend support to switch the **active engagement at runtime** (re-point the per-engagement skill scan + RAG index roots); the global tier persists |
| Command palette + responsive | `Ctrl/Cmd+K` palette, thread-switch + approve/reject shortcuts; responsive collapse to icon rails → single-column add-in layout from the same components |
| Tests | shared-session, cross-surface run-lock, backend-survives-hub-close, three-pane responsive-collapse, attach-or-spawn, engagement-switch re-point, Electron-security smoke; add-in jest stays green after extraction |

### 1.2 Prerequisites (from Phases 1–5 — all DoD items must be green)

| Prior output | What Phase 6 builds on |
|---|---|
| P5 add-in components (`ModelSwitcher`, `ModeToggle`, `SkillList`, `OfflineBanner`, `KeySettings`, `StatusBar`, `ChatPanel`, diff cards) written **add-in-agnostic** (Phase 5 §10) | Extracted verbatim into the shared package; the hub renders them in the three-pane layout — left pane gets `SkillList` + key/model settings, the input bar gets `ModelSwitcher` + `ModeToggle`, the right pane gets the diff cards |
| P5:D69 backend-central run-lock **queue** (`RunLockService`, `queueStatus` SignalR) | Cross-surface enforcement is **automatic** — the queue is a backend singleton; the hub only renders `queueStatus` (Phase 5 §10) |
| P5:D6A `llmStatus` broadcast + `GET /api/health/llm` | The hub's offline indicator subscribes to the **same** SignalR event as the add-in's AI dot (Phase 5 §10) |
| P5:D60 per-request `presetId` on the chat payload | The hub's mid-session model switch reuses the exact mechanism — no session reset (Phase 5 §10) |
| P5:D67 machine-local key custody (`ISecretStore`, `PUT /api/settings/llm-key`) | One backend = one credential store; a key set from either surface works in both; the hub's first-run setup calls the same endpoint (Phase 5 §10) |
| P5:D63 engagement-scoped skills (`{Engagement:RootPath}/skills/`) | The hub's engagement switcher re-points the per-engagement skill scan on switch; the global tier persists (Phase 5 §10) |
| P5 audit entries carrying `skill_ids`/`skill_hash`/`run_mode`; system prompt **v6** | The hub's audit-log viewer renders/tolerates these fields; any prompt change extends v6 (Phase 5 §10) |
| P1 `{port, token}` file + `SecurityMiddleware` (token + Origin + Host, loopback-only) | The hub reads the file (Electron has filesystem access — unlike the WebView2 add-in) and authenticates every call with the token; Host/Origin already enforced |
| P1–P5 `/api/audit/chat`, `/api/audit/commit`, `/api/files`, `/api/skills`, `/api/models`, `/api/index/*`, audit read | The hub calls the **same** API the add-in does; the only genuinely new endpoints are engagement listing/switching (§4.6) |

### 1.3 Explicitly out of scope (do not build, even if tempting)

- **Packaging, code-signing, notarization, auto-update, MSI/PKG, manifest deployment** — **Phase 7** (§13). Phase 6 runs the hub from a dev build (`electron .` / dev server); it does not produce a signed installer.
- **Workflow builder** (prompt → React Flow graph) and the **`Automations`** left-pane feature — **Release 2** (§4.2, §6.9). The hub renders the `Automations` entry **disabled/placeholder** only.
- **In-app skill authoring/validation UI** (write `SKILL.md` from the hub) — **Release 2** (§6.13). The hub lists + toggles skills; authoring stays "drop a folder."
- **Word task pane, Excel on the web, AI-assisted generic Excel editing** — Release 2 (§3.4, §4.2). The hub has **no Office.js** access (§5.2) and never writes cells directly.
- **Multi-engagement-at-once / concurrent active engagements** — v1 keeps **one active engagement**, switchable at runtime. Team/network index sharing stays Release 3 (§3.6/§4.3).
- **New agent tools, new math, new RAG, new providers** — Phase 6 changes **no** `Core`/`Infrastructure` agent code beyond the runtime engagement-root re-point (§4.6). If a "fix" here touches `AgentRunner`, `SqlGuard`, the gateway resolver, or the hash chain, it is out of scope.
- **Backend changes to the run-lock, offline probe, or audit chain** — already cross-surface-ready (Phase 5 §10); the hub only observes them.

---

## 2. Fixed decisions for Phase 6 (do not re-litigate during execution)

| # | Decision | Rationale / source |
|---|---|---|
| D70 | **The hub is a three-pane agentic workspace** — left (navigation/context) · middle (agent-chat) · right (diff/proposal review) — in the **locked dark-mode-first** aesthetic (light theme available; monospace for code/SQL/diffs; restraint over chrome; color reserved for meaning). This is a **hub-only arrangement**, not new function: each pane *places* a §6.2 panel. | §6.2.1 "locked 2026-06-13"; the layout places §6.2 panels, it doesn't add function |
| D71 | **Shared components are extracted, never forked.** The ~80% add-in/hub-common React moves into one shared package; both surfaces import it **unchanged**. The right pane's diff cards and the middle pane's chat are *literally the same components* the add-in renders. The add-in's existing jest suite **must stay green** after the move (mechanical extraction, no behavior change). | §6.2 "the component library is built once, used in both"; §6.2.1 "never a fork" |
| D72 | **Attach-or-spawn, never kill-on-quit.** On launch the hub reads the `{port, token}` file and **attaches** if a healthy backend answers; otherwise it **spawns the backend detached** (`{ detached: true }`, `unref()`), waits for the port/token file, and connects. There is **no** `before-quit` kill hook — the backend outlives the hub by design. The hub is single-instance. | §9.3 (incl. the `main.js` sketch) — resolves the earlier child-process contradiction |
| D73 | **The backend owns its lifecycle; the hub is a client.** Closing the hub window never stops the backend. The **only** stop is the tray/menu-bar **"Quit Auditor Copilot (stop agent)"**. Phase 6 *verifies* the installer-registered autostart end-to-end with the hub; it does not re-implement autostart (that's the installer, Phase 7). | §9.3 — "closing the hub window never stops the backend"; the add-in shipped before the hub and must keep a backend |
| D74 | **The backend is the single source of truth for both surfaces.** The hub keeps **no state-of-record** the backend doesn't own — files, skills, proposals, audit log, session, run-lock, and online status all live in the backend and reach the hub over the same SignalR hub the add-in uses. A file indexed in the hub is live in the add-in (and vice versa) because there is one session, not a sync. | §5.2 "the backend is the source of truth for both"; §6.2 "session sharing" |
| D75 | **Cross-surface run-lock is observation, not new code.** The run-lock queue is a backend singleton (P5:D69); when the hub connects to the same backend, a run in either surface enqueues the other **automatically**. The hub only **renders `queueStatus`** (and `llmStatus`). No backend change to the lock, the probe, or the chain. | §16.1 "the run-lock lives in the backend; both surfaces observe it via SignalR"; Phase 5 §10 |
| D76 | **Responsive collapse degrades to the add-in layout.** Above the breakpoint: three panes (side panes collapse to icon rails first). Below it: the **single-column** stack `StatusBar → Chat → Diff cards` — which **is** the add-in's §6.4 layout, rendered from the **same shared components**. The single-column path is not a separate build; it is the same tree at a narrow width. | §6.2.1 "below a breakpoint the hub falls back to the single-column stack — which is the add-in's layout"; §6.4 |
| D77 | **Keyboard-first.** A `Ctrl/Cmd+K` command palette (thread switch, jump-to-audit-log, new thread, toggle skill, switch preset) plus approve/reject and thread-switch shortcuts. "An auditor who uses Cursor feels at home instantly." | §6.2.1 aesthetic direction (locked) — keyboard-first, `Ctrl/Cmd+K` palette |
| D78 | **Hub-only panels fill the left/right panes; the add-in does not get them.** Engagement/project manager, file manager (machine-wide browse), threads/history, and the audit-log viewer are **hub-only** (§5.2: the add-in is sandboxed to the open workbook). The add-in stays middle (chat) + right (diff list) only — Excel itself is its "left/context" pane. | §6.2.1 "boundary with the add-in"; §5.2 capability table |
| D79 | **Electron renderer is hardened and talks to the backend like the add-in.** `contextIsolation: true`, `nodeIntegration: false`, a narrow `preload` IPC bridge for the few main-process needs (read `{port,token}` file, OS file-picker, spawn). All agent/data traffic goes over the **token-authed localhost HTTP/WS** to the backend — the renderer never reaches the agent except through the same API the add-in uses. | §6.2 (Electron shell + Node in main only); §6.1 security model (token, Origin, Host, loopback) applies to the hub identically |
| D7A | **One active engagement, switched at runtime.** The hub's engagement switcher re-points the backend's **active engagement root** (per-engagement skill scan + RAG index sidecar); the **global** knowledge/skill tier persists across switches. v1 does **not** run two engagements concurrently. "Archive/delete engagement" remains a folder operation (§8.1) and takes that engagement's `skills/` with it. | §6.2 "projects/clients — point it at a folder"; §6.13 two-tier model; Phase 5 §10 "skills are engagement-scoped" |
| D7B | **Phase 6 adds no math, no agent capability, no provider.** It is a shell + lifecycle + shared-session phase. The only backend addition is the runtime engagement-switch endpoint (§4.6). If a change here touches `AgentRunner`/`SqlGuard`/gateway/hash-chain it is out of scope (§1.3). | §13 Phase 6 "the hub reuses its components"; deliberately late so the add-in proved the model first |

---

## 3. Repository layout (additions to Phase 5)

```
AuditorCopilot/
  specs/
    PHASE_6_STANDALONE_HUB.md          ← this file
    PHASE_6_E2E_RESULTS.md             ← E2E checklist (T-691)
  docs/
    ADR-006-phase6-hub.md              ← in-task decisions (T-694)
  src/
    shared/                            ← NEW: extracted shared React component library (D71)
      components/
        ChatPanel.tsx                  ← moved from addin/taskpane (unchanged behavior)
        DiffCard.tsx  DiffCardList.tsx ← moved (the §6.10 Propose→Diff→Commit cards)
        ModelSwitcher.tsx  ModeToggle.tsx  SkillList.tsx
        OfflineBanner.tsx  KeySettings.tsx  StatusBar.tsx
        AnswerCard.tsx                 ← Phase 4 RAG answer card
      state/
        store.ts                       ← Zustand store shape (backend-reflective); surface-agnostic
        signalr.ts                     ← SignalR client wiring (queueStatus, llmStatus, run events)
      api/
        client.ts                      ← getModels/getSkills/postChat/commit/files/... (token-authed)
      theme/
        tokens.ts                      ← dark-first design tokens (color = meaning, monospace, §6.2.1)
      package.json                     ← @auditorcopilot/shared (consumed by addin + hub)
    addin/                             ← now CONSUMES src/shared (imports swapped; no behavior change)
      src/taskpane/                    ← thin: Office.js binding + single-column composition of shared
    hub/                               ← NEW: Electron hub (D72/D79)
      main/
        main.ts                        ← attach-or-spawn, single-instance, tray, no kill-on-quit (§9.3)
        backend-bootstrap.ts           ← readPortTokenFile / healthCheck / spawnDetached / wait
        tray.ts                        ← tray + "Quit Auditor Copilot (stop agent)" (D73)
        preload.ts                     ← narrow contextBridge IPC (port/token, file-picker, spawn)
      renderer/
        App.tsx                        ← three-pane shell + responsive collapse (D70/D76)
        layout/
          ThreePaneLayout.tsx          ← left | middle | right; icon-rail + single-column breakpoints
          LeftPane.tsx                 ← engagement switcher · threads · skills · file manager · automations(disabled)
          MiddlePane.tsx               ← <ChatPanel> + <ModelSwitcher> + <ModeToggle> (from shared)
          RightPane.tsx                ← <DiffCardList> + audit-log jump (from shared)
        panels/
          EngagementManager.tsx        ← list/create/point-at-folder/switch active (D7A; §4.6)
          FileManager.tsx              ← machine-wide browse (IPC picker) + add via /api/files + dots
          ThreadHistory.tsx            ← resumable runs list
          AuditLogViewer.tsx           ← read-only chronological; renders skill_ids/skill_hash/run_mode
          CommandPalette.tsx           ← Ctrl/Cmd+K (D77)
      electron-builder.yml             ← present but UNUSED in Phase 6 (packaging is Phase 7) — stub
      package.json
    backend/
      AuditorCopilot.Backend/
        Api/
          EngagementsController.cs     ← NEW: GET /api/engagements; POST (register); PUT active (§4.6)
        Services/
          ActiveEngagementService.cs   ← NEW: runtime active-root switch → re-point skill scan + index
      AuditorCopilot.Core/
        Engagements/
          IActiveEngagement.cs         ← NEW seam: current root + change notification (Core)
  tests/
    AuditorCopilot.Backend.Tests/
      EngagementSwitchTests.cs         ← switch re-points skill scan + index root; global tier persists
    hub/                               ← NEW: hub tests (jest + Electron harness)
      attachOrSpawn.test.ts            ← attach when healthy; spawn detached when not; single-instance
      backendSurvivesClose.test.ts     ← window close does NOT stop backend; tray quit does
      threePaneResponsive.test.tsx     ← breakpoints → icon rails → single-column add-in layout
      sharedSession.test.tsx           ← file indexed in hub appears in add-in state (mocked SignalR)
      crossSurfaceRunLock.test.tsx     ← run in one surface → queueStatus busy in the other
      electronSecurity.test.ts         ← contextIsolation on; nodeIntegration off; no remote module
    addin/                             ← existing jest suite — MUST stay green after the shared extraction
```

Dependency rules: `Backend → Infrastructure → Core` unchanged; the new `IActiveEngagement` is a **Core interface** with a Backend/Infra impl (no platform refs in `Core`). On the JS side a new rule: `addin → shared` and `hub → shared`; **`shared` imports neither** (no Office.js, no Electron, no Node in the shared package — that is what makes it render in both surfaces).

---

## 4. Component specifications

### 4.1 Shared component library extraction (§6.2 — D71)

**The move, not a rewrite.** Today the Phase 1–5 components live under `src/addin/src/taskpane/`. Phase 6 relocates the surface-agnostic ones into `src/shared/` (a workspace package `@auditorcopilot/shared`) and rewrites the add-in's imports to point at it. **No component behavior changes.** The guarantee is the existing add-in jest suite passing untouched after the move (any required test edit is an import path, never an assertion).

- **Moved (shared):** `ChatPanel`, `DiffCard`/`DiffCardList`, `AnswerCard`, `ModelSwitcher`, `ModeToggle`, `SkillList`, `OfflineBanner`, `KeySettings`, `StatusBar`, the Zustand `store`, the SignalR client, the typed `api/client`, and the design tokens.
- **Stays add-in-only:** the Office.js binding (`Excel.run` read-selection / write-cell / tint / scroll-to-range) and the single-column task-pane composition. The hub provides its own composition (three-pane).
- **Stays hub-only:** the Electron shell, the three-pane layout, and the hub-only panels (§4.5).

**The seam that makes this work** was set in Phase 5 §10: the moved components take their data via props/store, with **no Office.js assumptions**. The "Approve" action is a prop callback — the add-in wires it to `Excel.run` + `/commit`; the hub disables it with an **Approve in Excel** hint because it cannot stale-check or write a workbook.

### 4.2 Electron shell & security (§6.2 — D79)

- **Two processes:** a **main** process (full Node/filesystem) and a **renderer** (Chromium, runs the shared React). The renderer is hardened: `contextIsolation: true`, `nodeIntegration: false`, `sandbox: true` where compatible, `webSecurity` on, no `@electron/remote`.
- **Preload bridge** (`contextBridge.exposeInMainWorld`) exposes only: `readBackendInfo()` → `{port, token}` (main reads the file the renderer can't), `pickFiles()` → OS file dialog paths (for the file manager), and `backendState` events (spawned/attached/stopped). Everything else — chat, files, skills, models, commit, audit — goes over the **token-authed localhost HTTP/WS** straight from the renderer's `api/client`, identical to the add-in.
- **Why not give the renderer Node?** Same threat model as §6.1: keep the attack surface narrow. The renderer is treated like any web origin; the backend's token + Origin + Host checks (loopback-only) are the same defense the add-in relies on. The hub's *extra* power (filesystem, spawn) lives in the **main** process behind the narrow IPC bridge, not in the page.

### 4.3 Three-pane workspace layout (§6.2.1 — D70)

`ThreePaneLayout` composes three regions; each *places* a §6.2 panel (no new function):

- **Left — navigation & context (`LeftPane`):** engagement/project switcher at top; **New thread** + **Skills** (`<SkillList>` from shared) + **Automations** (disabled Release-2 placeholder); a **threads/history** list (resumable runs); the **file manager** with index-status dots. Plus the hub's settings affordances — `<KeySettings>` and the model/preset defaults — surfaced here (the add-in docks `ModelSwitcher` in the input bar; the hub also keeps it in the input bar but exposes key/preset config in the left pane). This is "what am I working on."
- **Middle — agent/chat (`MiddlePane`):** `<ChatPanel>` (the active thread's conversation + live token-streamed narration), the prompt input, `<ModeToggle>` (agent/chat), and `<ModelSwitcher>` docked in the input bar. This is "drive the agent."
- **Right — diff/proposal review (`RightPane`):** `<DiffCardList>` (old/new/delta + reasoning + expandable citation), per-card Approve/Reject, **bulk approve**, and a jump to the audit-log viewer. This is "adjudicate the output" — and (with the add-in's identical card) the **only** path that commits a change.

**Aesthetic (locked, §6.2.1):** dark-mode-first with a light theme via `theme/tokens.ts`; quiet, dense; monospace for code/SQL/diffs, clean sans for prose; no ribbons, minimal borders; color reserved for **meaning** — red struck-through old / green new in diffs, gray/yellow/green index dots, busy/offline state dots.

### 4.4 Shared session & the approve path (§5.2 / §6.2 — D74)

Both surfaces connect to the **same backend + SignalR hub**. The hub's store is a reflection of backend state, kept in sync by the same SignalR events the add-in uses (`fileIndexed`, run streaming events, `queueStatus`, `llmStatus`, audit appends). Consequences:

- A file added/indexed in the hub raises the backend's existing index event → the add-in's store updates → it appears in the add-in **with no re-add** (§0 step 4). The reverse holds.
- A proposal generated by a hub-initiated run is the same backend `Proposal` the add-in would render; if both surfaces are open, both show it.
- **Approve from the hub — the honest limit (§6.10):** the hub has no Office.js, so it cannot stale-check or write the workbook. Hub proposal cards are reviewable and rejectable, but approval is disabled with an **Approve in Excel** hint. Only the add-in may record `approved`, after its re-read and successful write. Phase 6 does **not** add server-side workbook writing.

### 4.5 Hub-only panels (§6.2 / §5.2 — D78)

- **`EngagementManager`** — create an engagement (name + point at a folder), see the list, **switch the active engagement** (§4.6), set per-engagement materiality + active skills. v1: one active at a time.
- **`FileManager`** — browse the machine via the IPC file picker (the hub's reach beyond the open workbook, §5.2), add source docs (`POST /api/files` — the existing Phase 2 registry / Phase 4 indexer), show gray/yellow/green status dots. No new backend file API.
- **`ThreadHistory`** — list past and active agent runs (from the audit log / run records), each resumable into the middle pane.
- **`AuditLogViewer`** — read-only chronological view of proposals/approvals/rejections/generations across the engagement; renders the Phase 5 fields (`skill_ids`, `skill_hash`, `run_mode`, `model_used`) and tolerates their absence on old rows. Reads the existing audit API; no schema change.
- **`CommandPalette`** — `Ctrl/Cmd+K` (§4.7).

### 4.6 Active-engagement switch (backend addition — D7A)

The single genuinely new backend surface. Today `Engagement:RootPath` is fixed config (the add-in serves one engagement). The hub makes it switchable at runtime.

- **`IActiveEngagement` (Core):** `string CurrentRoot { get; }` + a change event. Backed by `ActiveEngagementService` (Backend) holding the current root.
- **`EngagementsController`:**
  - `GET /api/engagements` → `{ active, engagements: [{ id, name, rootPath }] }` (registered engagements; v1 may persist a small list file under the app data dir).
  - `POST /api/engagements` `{ name, rootPath }` → registers (validates the folder exists and is readable).
  - `PUT /api/engagements/active` `{ id }` → sets the active root → **re-points** (a) the `SkillRegistry`'s per-engagement scan dir (`{root}/skills/`) and (b) the RAG retriever's per-engagement index sidecar (`{root}/.audit_index.db`). The **global** skill + knowledge tier is untouched (§6.13 / D7A). Broadcasts an `engagementChanged` SignalR event so both surfaces refresh files/skills.
- **No re-index on switch:** switching points at the engagement's existing `.audit_index.db`; it does not re-embed. Files added afterward index as today.
- **Run-lock interaction:** switching engagements while a run is active is rejected with a clear message (don't swap evidence under a running agent) — reuse the run-lock state, not new locking.

All new routes go through the existing `SecurityMiddleware` (token + Origin + Host) — no exemptions.

### 4.7 Command palette & keyboard (§6.2.1 — D77)

`CommandPalette` (`Ctrl/Cmd+K`) offers: new thread, switch thread, jump to audit log, toggle a skill, switch model preset, switch engagement. Plus global shortcuts: approve/reject the focused diff card, next/previous thread. Shortcuts are defined once in the hub renderer (the add-in's `Ctrl+K` inline-command on a selected range is separate and stays add-in-only — it depends on Office.js selection).

### 4.8 Responsive collapse (§6.2.1 / §6.4 — D76)

`ThreePaneLayout` watches width against two breakpoints:
- **Wide:** full three panes.
- **Medium:** side panes collapse to **icon rails** (click to expand as overlays); middle stays full.
- **Narrow (below the add-in breakpoint):** render the **single-column** stack `StatusBar → Chat → Diff cards` — the exact composition the add-in uses (§6.4), from the **same shared components**. This is the same React tree at a narrow width, not a second implementation (the test asserts the single-column tree mounts the same component instances).

### 4.9 Backend bootstrap in the hub main process (§9.3 — D72/D73)

`backend-bootstrap.ts` implements the §9.3 sketch:

```ts
// main process, on app 'ready'
const info = await readPortTokenFile();              // backend already running?
if (!info || !(await healthCheck(info))) {           // GET /healthz with the token
  spawn(backendBin, [], { detached: true, stdio: 'ignore' }).unref();
  await waitForPortTokenFile();                       // poll for the file the backend writes
}
createWindow(await readPortTokenFile());              // hub is just a client
// NO app.on('before-quit', kill) — the backend outlives the hub by design.
```

- **Single-instance hub:** `app.requestSingleInstanceLock()`; a second launch focuses the existing window and exits.
- **Tray (`tray.ts`):** a tray/menu-bar item with **"Quit Auditor Copilot (stop agent)"** that calls the backend's shutdown (the same action the installer-registered tray exposes, §9.3) — the hub's tray and the backend's autostart tray converge on one "stop" path. Closing the **window** only hides/exits the hub UI; it never calls shutdown.
- **Backend binary path:** in Phase 6 dev, the spawn target is the locally built backend (`dotnet run`/published dir); the *installer-registered* autostart is Phase 7. Phase 6 verifies both the spawn path (cold) and attach-to-autostarted (warm) work.

### 4.10 Offline & status indicators (§16.2 — reuse)

The hub subscribes to `llmStatus` (D6A) exactly as the add-in does; `<StatusBar>` + `<OfflineBanner>` from shared render online/offline and the "AI reasoning unavailable — offline. Local search and queries still work." banner. The capability matrix holds: file browse, DuckDB queries, RAG retrieval, and indexing keep working in the hub offline — they never call the LLM. No new health code.

### 4.11 Configuration additions (Phase 6)

| Key | Default | Notes |
|---|---|---|
| `Engagements:RegistryPath` | app-data `engagements.json` | small persisted list of registered engagements (id/name/root); v1 file-based (§4.6) |
| `Hub:BackendBinPath` | resolved relative to the app | spawn target for cold-start (§4.9); dev points at the local publish dir |
| `Hub:HealthTimeoutMs` | `2000` | attach `/healthz` probe timeout before deciding to spawn |
| `Hub:SpawnWaitMs` | `15000` | max wait for the `{port,token}` file after spawn before surfacing a start error |

Existing `Llm:*`, `Skills:*`, `Security:*`, and the fixed add-in port (§9.5) are unchanged — the hub uses dynamic hub↔backend ports via the port file (§9.5: "dynamic ports apply only to hub↔backend communication"); the add-in URL stays the fixed registered port.

---

## 5. Golden dataset (fixtures — built before the code that consumes them)

Phase 6 is UI/lifecycle, so the "golden dataset" is **harness fixtures**, not new accounting data — the verticals' golden data (Phase 1–4) is reused unchanged through the same backend.

- **`tests/hub/fixtures/port-token.json`** — a fake `{port, token}` file for attach-or-spawn tests (one "healthy backend present" variant, one "stale/absent" variant).
- **A fake backend stub** (mocked `/healthz`, `/api/files`, `/api/audit/*`, SignalR `queueStatus`/`llmStatus`/`fileIndexed`/`engagementChanged`) so the renderer/shared-session/run-lock tests run without a real backend.
- **Two registered engagements** (`ClientA`, `ClientB`) each with a `skills/` dir and a tiny `.audit_index.db`, for the engagement-switch re-point test (assert the active skill scan + index root move; the global tier persists).
- **Reuse** the Phase 2 two-file reconciliation engagement and the Phase 5 `lease-workpaper` skill for the live §0 demo (real backend), so the hub demo exercises a real run, not a stub.

---

## 6. Test plan (write alongside the code — §17, §13 Phase 6)

| Suite | Cases (minimum) |
|---|---|
| **Shared extraction regression** (addin jest) | the **entire existing add-in suite stays green** after components move to `@auditorcopilot/shared` (only import paths changed); diff card, chat, model switcher, mode toggle, skill list, offline banner, key settings behavior identical |
| **Attach-or-spawn** (hub) | healthy port/token file present → **attach** (no spawn); absent/stale → **spawn detached** (`detached:true`, `unref`) then connect; second hub launch hits the single-instance lock and focuses the first |
| **Backend-survives-close** (hub) | closing the window does **not** invoke backend shutdown (no `before-quit` kill); the tray **"Quit"** *does* call shutdown; after window-close a stubbed add-in client still gets `200`/expected from the backend |
| **Electron security** (hub) | renderer config asserts `contextIsolation:true`, `nodeIntegration:false`, no remote module; the preload exposes only the whitelisted bridge methods; the renderer's data calls carry the session token |
| **Three-pane responsive** (hub, jsdom) | wide → three panes; medium → side panes are icon rails; narrow → the **single-column add-in composition mounts the same component instances** (assert shared `ChatPanel`/`DiffCardList` identity, §6.2.1/§6.4) |
| **Shared session** (hub, mocked SignalR) | a `fileIndexed` event from the backend updates **both** the hub store and a co-mounted add-in store from the same shared store/SignalR client; a file added via the hub's `/api/files` mock shows in the add-in's list |
| **Cross-surface run-lock** (hub, mocked SignalR) | a run started in surface A emits `queueStatus` → surface B renders *"queued (position 1)"*; release drains → B flips to running; an **approve in B succeeds while A streams** (lock-exempt); no new backend lock code is exercised (the queue is the P5 singleton) |
| **Engagement switch** (Backend.Tests) | `PUT /api/engagements/active` re-points the per-engagement skill scan dir + RAG index sidecar; the **global** skill/knowledge tier is unchanged; `engagementChanged` broadcast; switching during an active run is rejected; no re-embed on switch |
| **Audit-log viewer tolerance** (hub jest) | renders rows with and without `skill_ids`/`skill_hash`/`run_mode`/`model_used` (old + new chains); never crashes on a null Phase-5 field |
| **Offline in the hub** (hub, mocked) | `llmStatus:false` → `<OfflineBanner>` shows; file browse + a mocked DuckDB query + RAG retrieval still respond; reconnect → banner clears (reuses the P5 components, asserts wiring) |
| **E2E — two-surface** (manual, checklisted) | the §0 ten-step session on Windows desktop Excel + the hub; results in `specs/PHASE_6_E2E_RESULTS.md` |
| **E2E — Mac** (manual) | same checklist on Mac (menu-bar tray, LaunchAgent autostart, native paths, universal binary spawn are the OS-specific risks) |

CI: `dotnet test`, add-in build/Jest, and hub type-check/build/Jest are green required. **All Phase 1–5 suites must remain green** — the shared-component extraction is the single biggest regression hotspot; a red add-in suite blocks merge. Real-provider tests stay in the separate non-blocking suite.

---

## 7. Task list

> **Conventions:** ID `T-6xx`; **Size** S ≈ ≤1 day, M ≈ 2–4 days, L ≈ 1 week+; **Deps** = must be complete.
> Prior-phase IDs referenced as `P1:`–`P5:`. Acceptance = the task is done when that statement is demonstrably true. Workstreams B–G run largely in parallel after A.

### Workstream A — Scaffolding, shared extraction, config

- [x] **T-601 · M · deps: P5:T-594** Create the `@auditorcopilot/shared` workspace package and **move** the surface-agnostic components/store/SignalR/api/tokens out of `src/addin` per §3/§4.1; rewrite add-in imports. **No behavior change.**
  *Acceptance:* the full **existing add-in jest suite passes unchanged** (only import paths edited); `shared` imports no Office.js/Electron/Node.
- [x] **T-602 · S · deps: T-601** Hub workspace scaffold: `src/hub` Electron app (main + renderer + preload), `npm test`/dev wiring, hardened `BrowserWindow` config per §4.2/D79.
  *Acceptance:* `electron .` opens a window rendering a placeholder three-pane shell from `shared`; `contextIsolation:true`/`nodeIntegration:false` asserted by `electronSecurity.test.ts`.
- [x] **T-603 · S · deps: P5:T-594** Config additions (§4.11): `Engagements:RegistryPath`, `Hub:BackendBinPath`, `Hub:HealthTimeoutMs`, `Hub:SpawnWaitMs`, validated on start like prior options.
  *Acceptance:* missing/invalid values fail fast with a clear message; defaults apply when unset.

### Workstream B — Backend lifecycle (attach-or-spawn, tray, survives-close)

- [x] **T-611 · M · deps: T-602** `backend-bootstrap.ts` + `main.ts`: read port/token, `/healthz` attach, **spawn detached** if absent, wait for the file, single-instance lock; **no `before-quit` kill** (§4.9/D72).
  *Acceptance:* `attachOrSpawn.test.ts` green — attach when healthy, spawn-detached when not, second instance focuses the first.
- [x] **T-612 · S · deps: T-611** `tray.ts`: tray/menu-bar item + **"Quit Auditor Copilot (stop agent)"** → backend shutdown; window-close hides/exits UI only (D73).
  *Acceptance:* `backendSurvivesClose.test.ts` green — window close does not stop the backend; tray Quit does.

### Workstream C — Three-pane layout, aesthetic, responsive, palette

- [x] **T-621 · M · deps: T-602** `ThreePaneLayout` + `LeftPane`/`MiddlePane`/`RightPane` composing shared components (§4.3); dark-first `theme/tokens.ts` (§6.2.1 aesthetic).
  *Acceptance:* the hub renders the §6.2.1 layout in dark mode; middle mounts shared `ChatPanel`+`ModelSwitcher`+`ModeToggle`, right mounts shared `DiffCardList`.
- [x] **T-622 · S · deps: T-621** Responsive collapse (§4.8/D76): wide → medium icon rails → narrow single-column = the add-in composition from the same components.
  *Acceptance:* `threePaneResponsive.test.tsx` green — narrow width mounts the same shared component instances as the add-in.
- [x] **T-623 · S · deps: T-621** `CommandPalette` (`Ctrl/Cmd+K`) + approve/reject + thread-switch shortcuts (§4.7/D77).
  *Acceptance:* palette opens on `Ctrl/Cmd+K`, switches threads and jumps to the audit log via keyboard.

### Workstream D — Shared session

- [x] **T-631 · M · deps: T-611, T-621** Wire the hub renderer's `api/client` + SignalR (from `shared`) to the attached backend using the token; reflect `fileIndexed`/run/`queueStatus`/`llmStatus` into the store (§4.4/D74).
  *Acceptance:* `sharedSession.test.tsx` green — a backend `fileIndexed` event updates the store; a hub `/api/files` add surfaces in a co-mounted add-in store.
- [x] **T-632 · S · deps: T-631, P5:D69** Render cross-surface run-lock + offline (§4.4/§4.10/D75): `queueStatus` → queue-position indicator; `llmStatus` → `OfflineBanner`.
  *Acceptance:* `crossSurfaceRunLock.test.tsx` green — run in one surface queues the other; approve while streaming succeeds; offline banner wiring asserted.

### Workstream E — Hub-only panels + engagement switch

- [x] **T-641 · M · deps: P5:T-594** Backend `IActiveEngagement` + `ActiveEngagementService` + `EngagementsController` (`GET`/`POST`/`PUT active`) per §4.6/D7A: switch re-points skill scan + index root; global tier persists; `engagementChanged` broadcast; reject switch during an active run.
  *Acceptance:* `EngagementSwitchTests` green — re-point verified, global tier untouched, no re-embed, switch-during-run rejected.
- [x] **T-642 · M · deps: T-621, T-641** `EngagementManager` + `FileManager` (IPC file picker → `POST /api/files` + status dots) + `ThreadHistory` (§4.5/D78).
  *Acceptance:* create/point/switch an engagement from the hub; add a file → status dot goes green; switching refreshes files/skills via `engagementChanged`.
- [x] **T-643 · S · deps: T-621** `AuditLogViewer` reading the existing audit API; renders `skill_ids`/`skill_hash`/`run_mode`/`model_used` and tolerates their absence (§4.5).
  *Acceptance:* hub jest green — rows with and without Phase-5 fields render without crashing.

### Workstream J — Integration, demo, close-out

- [ ] **T-691 · L · deps: B–E (T-612,T-622,T-623,T-632,T-642,T-643)** Two-surface E2E (mocked LLM at the gateway seam, real Excel + real hub): the §0 ten-step session on **Windows** desktop Excel; create `specs/PHASE_6_E2E_RESULTS.md`.
  *Acceptance:* §0 session passes on Windows; file indexed in hub appears in the add-in; a hub run blocks an add-in run; close hub → backend keeps serving the add-in; `VerifyChain()` true.
- [ ] **T-692 · S · deps: T-691** Same E2E on **Mac desktop Excel** (menu-bar tray, LaunchAgent autostart, universal-binary spawn, native paths are the risk).
  *Acceptance:* checklist passes on Mac; deviations filed with `phase-6`+`mac` labels.
- [ ] **T-693 · S · deps: T-691** Live-provider rehearsal: real key (via the API), a hub-initiated reconciliation run, mid-session preset switch, cross-surface queued run, offline pull/restore.
  *Acceptance:* runs live 3× consecutively: hub run + add-in queue interplay works, preset switch preserves context, offline banner appears while local search keeps working.
- [ ] **T-694 · S · deps: T-693** Phase 6 close-out: README (hub launch, attach-or-spawn, two-surface workflow, tray quit), ADR-006 (shared-extraction, attach-or-spawn/no-kill rationale, Electron security posture, engagement-switch re-point, hub-approve honest limit), `TECHNICAL_DESIGN.md` §13 Phase 6 checkboxes, Phase 7 contract notes.
  *Acceptance:* a new developer reproduces §0 from the README; `PHASE_6_E2E_RESULTS.md` committed with sign-off; all Phase 6 checkboxes ticked.

### Dependency graph (summary)

```
A: T-601 → T-602 → {T-611, T-621} ; T-603 (independent, after P5)
B: T-602 → T-611 → T-612
C: T-602 → T-621 → {T-622, T-623}
D: {T-611,T-621} → T-631 → T-632
E: P5 → T-641 ; {T-621,T-641} → T-642 ; T-621 → T-643
J: {T-612,T-622,T-623,T-632,T-642,T-643} → T-691 → {T-692, T-693} ; T-693 → T-694
```

Critical path: **T-601 → T-602 → T-611 → T-631 → T-632 → T-691 → T-693 → T-694**
Parallel fast paths: **T-621 → T-622/T-623** (layout) and **T-641 → T-642** (engagement) race the lifecycle chain and converge at T-691.

---

## 8. Definition of done (Phase 6 gate)

1. The hub opens as the **three-pane workspace** (§6.2.1) in the locked dark-mode-first aesthetic, on a **cold** machine (spawns the backend) and a **warm** one (attaches).
2. **Shared session works:** index files in the hub → open Excel → the add-in sees them immediately, same agent context (§0 steps 3–4).
3. **Cross-surface run-lock holds:** a run started in the hub blocks (queues) a run in the add-in, and vice versa, with a surfaced position — and no new backend lock code (the P5 singleton, D69/D75).
4. **The backend outlives the hub:** close the hub window → the backend keeps running → the add-in still works; the tray **"Quit"** is the only stop (§9.3/D73).
5. **The shared library is real, not forked:** the add-in and hub render the *same* `ChatPanel`/`DiffCardList`/etc.; the responsive narrow layout mounts the same instances; the **existing add-in jest suite is green** after extraction (D71).
6. **One active engagement, switchable at runtime:** the hub re-points the per-engagement skill scan + RAG index on switch; the global tier persists; switching during a run is rejected (D7A).
7. **Electron is hardened:** `contextIsolation` on, `nodeIntegration` off, a narrow preload bridge; the renderer reaches the agent only over the token-authed localhost API (D79).
8. All automated suites in §6 are green in CI with the LLM mocked; **all Phase 1–5 suites remain green**.
9. §0 session passes live on **Windows and Mac** desktop Excel (T-691/T-692/T-693).
10. Close-out (T-694) merged: README, ADR-006, design-doc §13 Phase 6 checkboxes ticked, Phase 7 contract notes.

---

## 9. Risks specific to Phase 6 execution

| Risk | Watch-for / fallback |
|---|---|
| **Shared-component extraction breaks the add-in** (the biggest hotspot) | Mechanical move only — no behavior edits; the **existing add-in jest suite green** is the gate (T-601 acceptance); revert is a path-only rollback; do the move in one focused commit |
| **`shared` accidentally pulls Office.js/Electron/Node** (defeats reuse) | Lint/dependency rule: `shared` may import neither; CI fails on a forbidden import; the Office.js binding and Electron shell stay in their surfaces |
| **Backend spawned as a doomed child / killed on quit** (the §9.3 contradiction) | `detached:true` + `unref()`, and **no `before-quit` kill**; `backendSurvivesClose.test.ts` is a required test; the window-close vs. tray-quit distinction is explicit in `tray.ts` |
| **Single-instance / double-bind** (two hubs, two backends, port clash §9.5) | `requestSingleInstanceLock` on the hub; the backend's own single-instance lock (§9.5) means a second spawn attaches/exits; surface "port in use" rather than silently moving |
| **Stale port/token file** (backend died but file remains) | `/healthz` probe (`Hub:HealthTimeoutMs`) before attaching; on failure, spawn fresh; the file is rewritten by the new backend |
| **Hub approve with no Office.js writes nothing to the workbook** | Approval is disabled in the hub with an **Approve in Excel** hint; only the add-in may stale-check, write, and record `approved`; do **not** add server-side workbook writing (out of scope) |
| **Engagement switch under a running agent swaps evidence mid-run** | `PUT /api/engagements/active` is **rejected** while a run is active (reuse run-lock state); test it (T-641) |
| **Electron renderer over-privileged** | Hardened config asserted by `electronSecurity.test.ts`; all data traffic over the token-authed API; no `@electron/remote` |
| **Mac-specific lifecycle** (menu-bar tray, LaunchAgent, universal-binary spawn path, `process.arch`) | T-692 Mac E2E is where these are proven; the spawn target resolves the correct backend binary by arch (§9.4); deviations filed with `mac` labels |
| **SignalR event divergence between surfaces** | One shared SignalR client + store (D71/D74); the cross-surface tests co-mount both surfaces against one mocked hub to catch divergence |

---

## 10. Contract notes for Phase 7 (packaging & distribution) to reuse

- **Attach-or-spawn is the runtime contract (D72):** Phase 7's **installer registers the backend autostart** (login item / LaunchAgent, §9.3) and the hub *attaches* to it; the hub's spawn path is the fallback when autostart is disabled. Packaging must ship the backend binary the hub spawns (`Hub:BackendBinPath`) per platform (`win-x64`/`osx-x64`/`osx-arm64`, §9.4).
- **The backend tray and the hub tray converge on one "stop" (D73):** Phase 7's installer-registered tray and the hub's tray both call the same backend shutdown; don't ship two competing stop paths.
- **`electron-builder.yml` is a stub in Phase 6:** Phase 7 fills it — universal `.dmg`/`.pkg` (Mac, §9.4) + `.exe`/`.msi` (Win), code signing (EV cert + notarization, §9.6), `electron-updater` (§9.7). The backend updates **in the same installer** (no separate backend updater).
- **Fixed add-in port vs. dynamic hub port (§9.5):** Phase 7 reserves/records the fixed registered add-in port and bakes it into the manifest; the hub↔backend port stays dynamic via the port file — don't conflate them.
- **Localhost HTTPS cert install is elevated (§9.5):** the cert trust step belongs in Phase 7's elevated installer, not hub first-run; the hub assumes a trusted localhost cert already exists.
- **Engagement registry + active-engagement state (§4.6):** persisted under app-data (`Engagements:RegistryPath`); Phase 7's installer/MDM packaging must preserve it across updates (treat as user data, not app data to overwrite).
- **The shared component library (`@auditorcopilot/shared`) is the single UI source:** Phase 7 packages it into both the add-in web assets (served at the fixed port) and the Electron renderer bundle — one build, two embeddings.
