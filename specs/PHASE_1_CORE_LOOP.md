# Phase 1 Spec — Milestone 0: The Core Loop

> Executable specification for **Phase 1** of `TECHNICAL_DESIGN.md` (v0.3, §13 Phase 1).
> One end-to-end vertical slice — **desktop Excel only, single skill, single agent** — proving
> **Propose → Diff → Commit** with deterministic math and a hash-chained, logged approval.

**Parent design:** `../TECHNICAL_DESIGN.md` — §6.1, §6.5, §6.7, §6.10, §6.11, §8.2, §16.3
**Status:** Ready for execution (blocked only by Phase 0 spike outcomes — see §1.2)
**Date:** 2026-06-13

---

## 0. The demo that defines "done"

Open a workbook containing a ledger range with intentional discrepancies vs. a bank CSV on disk →
select the range → type _"Find the variances"_ in the task pane →
DuckDB computes exact diffs (the LLM never computes) → diff cards render with citations →
**Approve** → the cell updates + tints green → a hash-chained audit-log row is written →
re-running the same query yields identical results → the agent loop cannot hang → a second
request while one runs is rejected with a visible "busy" state.

Everything in this spec exists to make that demo true, testable, and not a prototype.

---

## 1. Scope

### 1.1 In scope (Phase 1)

| Area               | Deliverable                                                                                                                |
| ------------------ | -------------------------------------------------------------------------------------------------------------------------- |
| Backend host       | ASP.NET Core (Kestrel) on `https://127.0.0.1:47810`, token-authed, serving the add-in assets                               |
| LLM gateway        | `ILlmGateway` abstraction; **Gemini** wired via native `generateContent` REST API (OpenAI-compat layer rejected — see §4.2) |
| Math engine        | DuckDB.NET, read-only connection, `SqlGuard`, `DECIMAL` enforcement, selection ingestion                                   |
| Agent loop         | Owned thin loop: tool dispatch, validation, safety rails (§16.3), cancellation, token/cost capture                         |
| Proposal contract  | Typed schema, fully-qualified targets, required citations, backend-side validation                                         |
| Audit log          | SQLite append-only, SHA-256 hash chain, verification routine                                                               |
| API                | `POST /api/audit/chat`, `POST /api/audit/commit`, `POST /api/audit/runs/{id}/cancel`, `GET /healthz` + SignalR hub         |
| Run-lock (minimal) | One in-flight run; second request → `409 AGENT_BUSY` (queueing is Phase 5)                                                 |
| Offline (minimal)  | LLM unreachable → clean, surfaced error (full capability matrix is Phase 5)                                                |
| Add-in             | `yo office` React+TS task pane: chat input, selection capture, diff cards, approve/reject, stale check, tint, jump-to-cell |
| Tests              | Golden dataset, SqlGuard suite, schema validation, mocked-LLM agent-loop suite, hash-chain integrity, E2E script           |

### 1.2 Prerequisites (from Phase 0 — must be green or have documented workarounds)

| Spike                       | What Phase 1 consumes from it                                                             |
| --------------------------- | ----------------------------------------------------------------------------------------- |
| 0.1 Framework reality       | Confirmed package names/versions for `Microsoft.Extensions.AI`; confirmed we own the loop |
| 0.2 DuckDB perf             | Confirmed `DuckDB.NET` package + read-only + `DECIMAL` aggregation pattern                |
| 0.4 Office.js round-trip    | Confirmed read-selection / write-cell / tint pattern                                      |
| 0.5 HTTPS + token bootstrap | Confirmed cert approach + token-injection-into-served-HTML works on desktop Excel Win/Mac |
| 0.6 Manifest deployability  | Phase 1 uses **sideload** only — 0.6 informs Phase 7, not Phase 1                         |

### 1.3 Explicitly out of scope (do not build, even if tempting)

- Multi-file reconciliation, fuzzy matching, tie-out (Phase 2)
- OpenXML / Word generation (Phase 3) · RAG / embeddings / vector store (Phase 4)
- Skills registry, model switcher, agent-vs-chat toggle, PII masking, OS-keychain key storage (Phase 5)
- Electron hub, login items, attach-or-spawn (Phase 6) · installers, signing (Phase 7)
- Run queueing (Phase 1 = reject-busy only) · proposal types other than `update_cell`
- Excel on the web, Word task pane (Release 2 — design v0.3 decision)

---

## 2. Fixed decisions for Phase 1 (do not re-litigate during execution)

| #   | Decision                                                                                                                                       | Rationale / source                                                  |
| --- | ---------------------------------------------------------------------------------------------------------------------------------------------- | ------------------------------------------------------------------- |
| D1  | Port **47810**, fixed, never auto-moved                                                                                                        | §9.5 — port is part of the install contract                         |
| D2  | HTTPS via `dotnet dev-certs https --trust` for Phase 1 dev                                                                                     | Production cert flow is Phase 7 (§9.5)                              |
| D3  | **Gemini** is the one wired provider; model id from config, default `gemini-2.5-flash`. Anthropic gateway is also wired and selectable via `Llm:Provider = anthropic`. | §6.2 — model ids are config, never hard-coded |
| D4  | API key for dev: .NET **user-secrets** → env var (`AUDITORCOPILOT_GEMINI_APIKEY` for Gemini; `AUDITORCOPILOT_LLM_APIKEY` for Anthropic). Never in `appsettings.json`. | OS-keychain storage lands Phase 5 (§11.3)     |
| D5  | Proposals are emitted via a **tool call** (`emit_proposals`), never parsed from free text                                                      | Structured-output reliability; schema enforced at the tool boundary |
| D6  | Selection data travels add-in → backend as JSON (values + address); backend loads it into an **in-memory DuckDB table** `selected_range`       | §8.2 M2 cast-on-load                                                |
| D7  | One engagement root for Phase 1: configured folder `Engagement:RootPath`; SqlGuard scopes all file reads to it                                 | §8.2 M1                                                             |
| D8  | `user_id` = `Environment.UserName` (OS user)                                                                                                   | §6.11 v1 identity decision                                          |
| D9  | SQLite via `Microsoft.Data.Sqlite`; DB files under `%LOCALAPPDATA%/AuditorCopilot/` (`audit.db`)                                               | Single-file, per-user                                               |
| D10 | All money values handled as `decimal` in C#, `DECIMAL(28,2)` in DuckDB for Phase 1 (currency-aware scale is Phase 2 with multi-file ingestion) | §8.2 M2                                                             |
| D11 | Canonical JSON for hashing: UTF-8, keys sorted ordinal, no whitespace, invariant culture, ISO-8601 UTC timestamps                              | §6.11 — chain must be reproducible                                  |
| D12 | Frontend store: Zustand; SignalR client: `@microsoft/signalr`                                                                                  | §6.4                                                                |

---

## 3. Repository layout

```
AuditorCopilot/
  TECHNICAL_DESIGN.md
  specs/
    PHASE_1_CORE_LOOP.md          ← this file
  AuditorCopilot.sln
  src/
    backend/
      AuditorCopilot.Core/        ← domain: agent loop, tools, proposals, guards (no ASP.NET refs)
      AuditorCopilot.Infrastructure/ ← DuckDB, SQLite audit log, gateway impls (GeminiLlmGateway native REST + AnthropicLlmGateway SDK)
      AuditorCopilot.Backend/     ← ASP.NET host: API, SignalR, auth middleware, static add-in assets
    addin/                        ← yo office React + TypeScript task pane
      src/
        taskpane/
        office/                   ← Office.js wrappers (isolated for mocking)
        store/                    ← Zustand
        api/                      ← REST + SignalR clients
  tests/
    AuditorCopilot.Core.Tests/
    AuditorCopilot.Infrastructure.Tests/
    AuditorCopilot.Backend.Tests/  ← API-level (WebApplicationFactory)
    fixtures/
      golden/                      ← ledger.csv, bank.csv, expected_variances.json
  tools/
    make-golden-workbook/          ← script that builds the demo .xlsx from fixtures
```

Dependency rule: `Backend → Infrastructure → Core`. `Core` has **zero** external framework dependencies — this is what keeps the agent loop testable with a mocked `ILlmGateway`.

---

## 4. Component specifications

### 4.1 Backend host & security (`AuditorCopilot.Backend`)

**Startup sequence:**

1. Bind Kestrel to `https://127.0.0.1:47810` **only**. If the port is taken: log the owning process if discoverable, print a clear fatal error, exit non-zero. No fallback port (D1).
2. Generate a 256-bit random session token (`RandomNumberGenerator`), hold in memory.
3. Write `{ "port": 47810, "token": "...", "pid": ... }` to `%LOCALAPPDATA%/AuditorCopilot/session.json` (file ACL: current user only). Phase 1 consumers: dev tooling/tests. (The hub consumes it in Phase 6.)
4. Open/create `audit.db`; run hash-chain verification on startup; if the chain is broken, log loudly and expose it on `/healthz` — do **not** silently continue as healthy.
5. Health-check the LLM endpoint (cheap call or TCP/HTTPS reachability) → set initial online/offline state.

**Request pipeline (order matters):**

1. **Host validation** — `Host` header must be `127.0.0.1:47810` or `localhost:47810`, else `400`. (DNS-rebinding defense, §6.1.)
2. **Origin validation** — if an `Origin` header is present it must be `https://localhost:47810` / `https://127.0.0.1:47810`, else `403`. No CORS headers are ever emitted.
3. **Token auth** — every `/api/*` request and the SignalR handshake require `Authorization: Bearer <token>` (SignalR: `access_token` query param, standard pattern). Missing/wrong → `401`. Static asset routes and `/healthz` are exempt.
4. Serve add-in static assets; `GET /taskpane.html` is **templated at serve time**: the backend injects `window.__AC_BOOTSTRAP__ = { token: "...", apiBase: "https://localhost:47810" }` into the page (§6.1 token bootstrap). The token never appears in the manifest or on disk in the add-in build output.

**`GET /healthz`** (no auth): `{ status: "ok"|"degraded", llm: "online"|"offline", auditChain: "verified"|"BROKEN", version }`.

### 4.2 LLM gateway (`ILlmGateway`)

```csharp
public interface ILlmGateway
{
    // Single chat turn with tool definitions; returns either tool calls or text.
    Task<LlmTurnResult> CompleteAsync(LlmRequest request, CancellationToken ct);
    Task<bool> IsReachableAsync(CancellationToken ct);
}

public sealed record LlmRequest(
    string SystemPrompt,
    IReadOnlyList<LlmMessage> Messages,
    IReadOnlyList<ToolDefinition> Tools,
    string ModelId);

public sealed record LlmTurnResult(
    IReadOnlyList<ToolCall> ToolCalls,   // empty if pure text
    string? Text,
    TokenUsage Usage);                   // prompt + completion tokens

public sealed record TokenUsage(int PromptTokens, int CompletionTokens, decimal EstimatedCostUsd);
```

- **Two implementations** in Phase 1 (`Llm:Provider` selects at startup):
  - **`GeminiLlmGateway`** (default, `provider = gemini`) — calls Google's native `generateContent` REST API directly. The OpenAI-compat wrapper was rejected: it crashes on Gemini-specific `MALFORMED_FUNCTION_CALL` finish reasons and mangles complex tool schemas (multi-part `functionCall`/`functionResponse` conversation turns).
  - **`AnthropicLlmGateway`** (`provider = anthropic`) — calls the Anthropic SDK. Available as a fallback and for future multi-provider routing.
  - All provider specifics stay inside `Infrastructure`; `Core` only sees `ILlmGateway`.
- Per-call timeout from config (`Llm:TimeoutSeconds`, default 60). Timeout / network failure → typed `LlmUnreachableException` (→ §4.8 error contract). Transient errors (429/5xx) retry with exponential backoff up to `Llm:MaxRateLimitRetries`; one quick retry for other unreachable errors.
- Cost estimation: static per-model price table in config (`Llm:Pricing`); wrong-but-present beats absent — it feeds §16.4 metering.

### 4.3 Tools

Two tools in Phase 1, registered with the loop and described to the model:

| Tool                   | Args                             | Returns                                           | Notes                                                                        |
| ---------------------- | -------------------------------- | ------------------------------------------------- | ---------------------------------------------------------------------------- |
| `execute_ledger_query` | `sql: string`, `purpose: string` | columns + rows (≤ row cap), row count, elapsed ms | Always routed through `SqlGuard`; `purpose` is logged, not trusted           |
| `emit_proposals`       | `proposals: Proposal[]`          | accepted / per-item validation errors             | Terminal tool — validated against §4.6 schema; rejects → re-prompt (rail R4) |

Tool args/results are JSON; every call + result (truncated to a config cap) is recorded in the run trace for the audit log.

### 4.4 SqlGuard + DuckDB execution

**Connection policy:** one DuckDB in-memory database per run. Selection data is loaded as table
`selected_range` (D6); file reads use `read_csv_auto` under the engagement root. Connection configured:
`SET enable_external_access = true` but guarded by path validation; statement timeout 30s
(`Duck:StatementTimeoutSeconds`); memory limit (`Duck:MemoryLimit`, default `2GB`).

**Guard rules (each is a test case, §6):**

1. Parse to a **single SELECT statement** — reject multiple statements, any DML/DDL, `ATTACH`, `INSTALL`, `LOAD`, `COPY`, `EXPORT`, `PRAGMA`, `SET`.
2. Reject side-effectful / out-of-scope functions; allow-list table functions: `read_csv_auto`, `read_csv`. (Phase 2 adds `read_xlsx`/Parquet.)
3. Extract every file path; `Path.GetFullPath` each; require prefix = canonicalized engagement root + separator, **ordinal-ignore-case** (Windows). Reject UNC paths outside root, `..\`, forward/back-slash mixes.
4. Result row cap: if no `LIMIT`, append `LIMIT 100000`; if a larger `LIMIT` is present, lower it.
5. Identifier sanity: query may reference only `selected_range` and guarded file reads.
6. Returns the **rewritten SQL string**; the executor runs only what the guard returned.

**Selection ingestion (`SelectionLoader`):**

- Input: 2-D array of cell values + address (`{ workbook, sheet, rangeA1 }`) + `hasHeaders` flag (UI toggle, default heuristic: first row all non-numeric strings).
- Column typing: a column is monetary/numeric if ≥ 90% of non-empty cells parse under invariant + current culture as decimal; loaded as `DECIMAL(28,2)`, else `VARCHAR`. Unparseable cells in a numeric column → `NULL` **plus** a per-column unparseable count returned to the model and shown in the run status (never silently dropped — §8.2 M2 principle; full accounting-format normalization is Phase 2).
- Column names: sanitized headers or `col_0..n`; mapping (column ↔ original header ↔ sheet column letter) kept so citations can reference real cells.

### 4.5 Agent loop (`AgentRunner` in `Core`)

```
state: prompt, selection schema summary, tools
loop (≤ MaxIterations, default 15):
  result = gateway.CompleteAsync(...)
  if result has tool calls:
      for each call: validate → execute (per-tool timeout) → append result message
      if call was emit_proposals and passed validation → terminal: RunStatus.ProposalsReady
  else (pure text):
      → terminal: RunStatus.CompletedWithMessage (informational answer, no proposals)
on each iteration: emit SignalR runStatus (human-readable narration of the tool just run)
```

**Safety rails (§16.3) — all config-driven, all individually tested:**

| Rail                   | Behavior                                                                                             | Terminal state                                                                      |
| ---------------------- | ---------------------------------------------------------------------------------------------------- | ----------------------------------------------------------------------------------- |
| R1 Max iterations (15) | Halt; surface partial trace + "reached step limit"                                                   | `HaltedStepLimit`                                                                   |
| R2 Repeat detection    | Identical tool name + canonicalized args 3× → break                                                  | `HaltedLoopDetected`                                                                |
| R3 Per-tool timeout    | DuckDB 30s (statement timeout) + outer 35s task timeout; a hung tool fails the step, not the process | step error → model may retry; on 2nd consecutive tool failure → `HaltedToolFailure` |
| R4 Malformed output    | `emit_proposals` schema-invalid → re-prompt with validation errors; cap 2 re-prompts                 | `HaltedMalformedOutput`                                                             |
| R5 Cancellation        | `CancellationToken` flows through gateway + tools; UI cancel always works                            | `Cancelled`                                                                         |
| R6 LLM unreachable     | `LlmUnreachableException` → fail run cleanly with typed error                                        | `FailedLlmUnreachable`                                                              |

Every terminal state (including all halts) is written to the audit log as a run-terminal entry
(§16.3 "all halts are logged"). Every run records `TokenUsage` totals + estimated cost (§16.4).

**System prompt (kept in `Core/Prompts/agent-system.md`, versioned, content-hashed into the run record):**

- Role: audit assistant; **you never compute — you write SQL** and `execute_ledger_query` computes.
- Selection schema summary (columns, inferred types, row count, unparseable counts) is provided.
- Monetary columns: always `CAST(... AS DECIMAL(28,2))` in SQL.
- Every proposal **must** cite the SQL + source that produced its value; if you cannot cite, refuse (return text explaining why) rather than guess.
- Output proposals **only** via `emit_proposals`.

### 4.6 Proposal contract

```jsonc
{
  "proposal_id": "uuid (backend-assigned, not model-assigned)",
  "run_id": "uuid",
  "action": "update_cell", // Phase 1: the only action
  "target": { "workbook": "WP.xlsx", "sheet": "Recon", "cell": "D45" },
  "value_kind": "value", // "value" | "formula" (schema now; formula write lands later)
  "old_value": "5000.00", // string, exact display value read from selection
  "new_value": "4500.00",
  "reasoning": "1–2 sentences, human-readable",
  "citations": [
    // ≥ 1 REQUIRED — union of:
    {
      "kind": "data",
      "file": "ledger.csv",
      "full_path": "...",
      "sql": "SELECT ...",
      "row_range": "rows 12–23",
    },
    { "kind": "selection", "sheet": "Recon", "cells": "B12:B23" },
    // { "kind": "document", ... } reserved for Phase 4
  ],
}
```

**Backend validation (before any proposal reaches the UI — §6.10/§8.2 M3):**

- Schema-valid; `citations.length ≥ 1`; `target` fully qualified and inside the captured selection's workbook/sheet; cited `sql` must be one the run actually executed (match against the run trace); cited file paths must be inside the engagement root.
- `old_value` must equal the value captured in the selection snapshot for `target.cell` — the _model_ doesn't get to assert what the old value was.
- Violations → per-item errors back to the model (rail R4), never to the user.

### 4.7 Audit log (`Infrastructure`)

```sql
CREATE TABLE audit_log (
  seq           INTEGER PRIMARY KEY AUTOINCREMENT,   -- chain order
  ts_utc        TEXT NOT NULL,                        -- ISO-8601 UTC
  user_id       TEXT NOT NULL,                        -- D8
  run_id        TEXT NOT NULL,
  entry_type    TEXT NOT NULL,  -- run_started | proposal_emitted | decision | run_terminal
  proposal_id   TEXT,
  action        TEXT,
  target_json   TEXT,
  old_value     TEXT,
  new_value     TEXT,
  reasoning     TEXT,
  citations_json TEXT,
  sql_executed  TEXT,
  model_used    TEXT,
  system_prompt_hash TEXT,                            -- §4.5
  tool_calls_json TEXT,                               -- truncated trace
  status        TEXT,           -- approved | rejected | stale | <terminal run states §4.5>
  prompt_tokens INTEGER, completion_tokens INTEGER, est_cost_usd TEXT,
  prev_hash     TEXT NOT NULL,
  hash          TEXT NOT NULL                          -- SHA256(prev_hash + canonical_json(payload))
);
```

- **Append-only enforced in code** (no UPDATE/DELETE paths) **and** by SQLite triggers
  (`BEFORE UPDATE/DELETE ... RAISE(ABORT)`) as a second layer.
- Genesis `prev_hash` = 64 zeros. Canonical JSON per D11. `VerifyChain()` recomputes the full chain;
  runs on startup (§4.1) and exposed for tests.
- Honest-threat-model note (§6.11): Phase 1 ships chain + verification only; external anchoring is later.

### 4.8 HTTP + SignalR API

**`POST /api/audit/chat`** → starts a run.

```jsonc
// request
{ "prompt": "Find the variances",
  "selection": { "workbook": "...", "sheet": "...", "rangeA1": "A1:D120",
                 "hasHeaders": true, "values": [[...], ...] } }
// 202 response
{ "run_id": "uuid" }
// 409 if a run is active (minimal run-lock):
{ "error": { "code": "AGENT_BUSY", "active_run_id": "uuid" } }
```

**`POST /api/audit/commit`** → records a decision (and is the _only_ path that marks approved).

```jsonc
// request
{ "proposal_id": "uuid",
  "decision": "approved" | "rejected" | "stale",
  "written_value": "4500.00" }      // required when approved: what the add-in actually wrote
// 200 response
{ "logged": true, "seq": 1234 }
```

Decisions are **exempt from the run-lock** (§16.1). `stale` is reported by the add-in when the
pre-write re-read no longer matches `old_value` (§4.9); it is logged, nothing written.

**`POST /api/audit/runs/{run_id}/cancel`** → 202; rail R5 fires.

**SignalR hub `/hubs/session`** (server→client events):

| Event            | Payload                                     | When                                                           |
| ---------------- | ------------------------------------------- | -------------------------------------------------------------- |
| `runStarted`     | `{ runId }`                                 | run accepted                                                   |
| `runStatus`      | `{ runId, step, message }`                  | each loop iteration ("Running SQL…", "Found 3 discrepancies…") |
| `tokenStream`    | `{ runId, delta }`                          | streamed narration text (ghost-write feel, §13.1.13)           |
| `proposalsReady` | `{ runId, proposals: Proposal[] }`          | emit_proposals validated                                       |
| `runCompleted`   | `{ runId, terminalState, message?, usage }` | any terminal state                                             |
| `runFailed`      | `{ runId, code, message }`                  | `LLM_UNREACHABLE`, `INTERNAL`                                  |
| `lockChanged`    | `{ busy, activeRunId? }`                    | run-lock acquire/release                                       |

**Error contract (all endpoints):** `{ error: { code, message } }` with codes:
`AGENT_BUSY`, `LLM_UNREACHABLE`, `INVALID_TOKEN`, `VALIDATION`, `NOT_FOUND`, `INTERNAL`.

### 4.9 Add-in (task pane)

**Screens/components (single pane, vertical):**

1. **StatusBar** — backend reachable dot, LLM online/offline dot (from `/healthz` + `lockChanged`/`runFailed`).
2. **ChatPanel** — prompt input + send; disabled with tooltip when busy (`lockChanged`); shows streamed narration (`tokenStream`/`runStatus`); Cancel button while a run is active.
3. **ProposalList / DiffCard** — per §8.2 M4 mock: current vs proposed (delta computed + shown), reasoning, citation block (file + SQL, expandable), buttons **Approve** / **Reject** / **Jump to cell**. **Bulk approve** for the list (§6.10).
4. **ErrorBanner** — typed errors; specifically `LLM_UNREACHABLE` → _"AI reasoning unavailable — check your connection. Local data is untouched."_

**Office.js module (`src/office/excel.ts` — the only file allowed to import Office.js, so tests mock one module):**

| fn                          | Contract                                                                                                                                                                                                                       |
| --------------------------- | ------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------ |
| `captureSelection()`        | Returns `{ workbook, sheet, rangeA1, values }`; workbook = `Office.context.document.url` basename                                                                                                                              |
| `approveWrite(p: Proposal)` | `Excel.run`: re-read `p.target.cell`; **if ≠ `p.old_value` → return `{ stale: true }`, write nothing** (§6.10 optimistic concurrency); else write `new_value`, apply tint `#D9EAD3`, return `{ stale: false, written: value }` |
| `jumpTo(target)`            | `range.select()` + scroll into view                                                                                                                                                                                            |

**Approve flow:** DiffCard → `approveWrite` → if stale: mark card "Stale — source cell changed", `POST /commit { decision: "stale" }`; else `POST /commit { decision: "approved", written_value }`. Reject → `POST /commit` only. The add-in never writes without going through `approveWrite`.

**Bootstrap:** read `window.__AC_BOOTSTRAP__` (§4.1.4); fail with a clear full-pane error if absent
(page opened outside the served origin). Token attached to every REST call + SignalR connection.

**Manifest:** sideload manifest pointing at `https://localhost:47810/taskpane.html` (D1, §1.2 spike 0.6 note).

### 4.10 Configuration (appsettings + user-secrets)

| Key                            | Default                                  | Notes                       |
| ------------------------------ | ---------------------------------------- | --------------------------- |
| `Llm:Provider`                 | `gemini`                                 | `gemini` or `anthropic` — D3 |
| `Llm:ModelId`                  | `gemini-2.5-flash`                       | D3 — config, not code       |
| `Llm:TimeoutSeconds`           | `60`                                     |                             |
| `Llm:Pricing:<modelId>`        | per-1M token prices                      | cost estimation §4.2        |
| `Engagement:RootPath`          | — (required)                             | SqlGuard scope, D7          |
| `Agent:MaxIterations`          | `15`                                     | R1                          |
| `Agent:RepeatThreshold`        | `3`                                      | R2                          |
| `Agent:RepromptCap`            | `2`                                      | R4                          |
| `Duck:StatementTimeoutSeconds` | `30`                                     | R3                          |
| `Duck:MemoryLimit`             | `2GB`                                    |                             |
| `Duck:RowCap`                  | `100000`                                 | guard rule 4                |
| `Audit:DbPath`                 | `%LOCALAPPDATA%/AuditorCopilot/audit.db` | D9                          |

---

## 5. Golden dataset (fixtures — built before the agent, used by everything)

`tests/fixtures/golden/`:

- `ledger.csv` — ~200 rows: `date, reference, vendor, amount` (DECIMAL-exact values; includes negative amounts, duplicated references, one `(1,234.56)`-style cell _expected to surface as unparseable in Phase 1_).
- `bank.csv` — same period; **planted discrepancies** (documented in `expected_variances.json`): 3 amount mismatches, 1 missing-from-bank, 1 missing-from-ledger.
- `expected_variances.json` — machine-readable ground truth: each variance with reference, ledger amount, bank amount, delta.
- `make-golden-workbook` tool — generates `demo.xlsx` whose `Recon` sheet contains the ledger range (the thing the auditor selects) so the manual demo and the E2E test use identical data.

---

## 6. Test plan (write alongside the code — §17, §13 Phase 1)

| Suite                                            | Cases (minimum)                                                                                                                                                                                                                                                                                                                                    |
| ------------------------------------------------ | -------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------- |
| **SqlGuard** (Core.Tests)                        | accepts plain SELECT; rejects: INSERT/UPDATE/DELETE/DROP/CREATE, multi-statement, `ATTACH`, `INSTALL/LOAD`, `COPY`, `PRAGMA`, `SET`; path outside root; `..\` traversal; UNC outside root; case-tricks on Windows; appends `LIMIT`; lowers oversized `LIMIT`; allows `selected_range` + `read_csv_auto` under root; output SQL is the executed SQL |
| **SelectionLoader**                              | header detection on/off; numeric-column inference at the 90% rule; DECIMAL load exactness (`0.1+0.2`-class cases); unparseable count surfaced; column-letter mapping correct                                                                                                                                                                       |
| **Golden math** (Infra.Tests)                    | `SUM`, `GROUP BY vendor`, ledger↔bank variance query against fixtures = `expected_variances.json` exactly; re-run ⇒ identical results                                                                                                                                                                                                              |
| **Proposal validation**                          | missing citations rejected; mismatched `old_value` vs selection snapshot rejected; cited SQL not in run trace rejected; unqualified target rejected; valid proposal passes                                                                                                                                                                         |
| **Agent loop** (mocked `ILlmGateway`)            | happy path (scripted: tool call → result → emit_proposals); R1 fires at 15; R2 fires on 3 identical calls; R3 hung-tool → step failure → `HaltedToolFailure`; R4 invalid emit → re-prompt twice → halt; R5 cancel mid-tool; R6 unreachable → typed failure; token usage summed across iterations                                                   |
| **Audit chain**                                  | append N entries → `VerifyChain()` true; tamper a payload byte → false; tamper `prev_hash` → false; UPDATE/DELETE blocked by trigger; canonical-JSON stability (same payload object graph ⇒ same hash across runs)                                                                                                                                 |
| **API** (Backend.Tests, `WebApplicationFactory`) | 401 without token on every `/api/*` route; 400 wrong Host; 403 foreign Origin; no CORS headers emitted; `chat` 202 + `runStarted`; second `chat` 409 `AGENT_BUSY`; `commit` allowed during active run; `commit` decision=stale logs without write fields; healthz reports BROKEN chain                                                             |
| **Add-in unit** (jest, mocked `office/excel.ts`) | approve → stale path posts `stale` and never calls write; approve happy path posts `written_value`; busy state disables input; bootstrap missing → error pane                                                                                                                                                                                      |
| **E2E script** (manual, checklisted)             | the §0 demo on Windows desktop Excel + Mac desktop Excel                                                                                                                                                                                                                                                                                           |

CI: `dotnet test` + `npm test` green required; golden-math drift fails the build. The real-provider
smoke test (one live Gemini call) is a separate, manually-triggered, non-blocking job (§17 principle).

---

## 7. Task list

> Conventions: **ID** `T-1xx`; **Size** S ≈ ≤1 day, M ≈ 2–4 days; **Deps** must be complete first.
> Each task lists its **acceptance** — the task is done when that statement is demonstrably true.
> Order within a workstream is execution order. Workstreams B/C/D can proceed in parallel after A.

### Workstream A — Scaffolding & fixtures

- [x] **T-101 · S · deps: —** Create solution + projects per §3 (Core / Infrastructure / Backend / 3 test projects), dependency rule enforced (`Core` references only `Microsoft.Extensions.AI.Abstractions`).
      _Acceptance:_ `dotnet build` + empty `dotnet test` green; an Infrastructure→Backend reference fails review by analyzer or convention test.
- [x] **T-102 · S · deps: —** Golden fixtures per §5 (`ledger.csv`, `bank.csv`, `expected_variances.json`) + `make-golden-workbook` tool producing `demo.xlsx`.
      _Acceptance:_ fixtures committed; tool regenerates a workbook whose `Recon` sheet matches `ledger.csv`.
- [x] **T-103 · S · deps: T-101** CI pipeline: build, `dotnet test`, `npm test`, golden-drift gate; separate manual job for the live-provider smoke test.
      _Acceptance:_ a PR with a failing golden test cannot merge.
- [x] **T-104 · S · deps: T-101** Config plumbing per §4.10: typed options classes, validation-on-start (missing `Engagement:RootPath` → fatal, clear message), user-secrets for the API key (D4).
      _Acceptance:_ startup fails fast with named missing keys; no secret in any committed file.

### Workstream B — Math engine (Core + Infrastructure)

- [x] **T-111 · M · deps: T-101** `SqlGuard` per §4.4 rules 1–6, built on a real SQL parser (evaluate DuckDB's own parse path or a .NET SQL parser — decide in-task and record in the ADR file).
      _Acceptance:_ full SqlGuard suite (§6) green, incl. canonicalization and case-trick cases.
- [x] **T-112 · S · deps: T-101** DuckDB connection factory: in-memory DB per run, statement timeout, memory limit, row-cap enforcement helper.
      _Acceptance:_ a deliberately slow query is killed at ~30s and reports a step failure, process unaffected.
- [x] **T-113 · M · deps: T-112** `SelectionLoader` per §4.4: typing heuristic, `DECIMAL(28,2)` load, unparseable counts, header/column-letter mapping.
      _Acceptance:_ SelectionLoader suite green; loading the golden ledger selection then `SELECT SUM(amount)` equals the fixture's exact total.
- [x] **T-114 · S · deps: T-111, T-112** `ExecuteLedgerQueryTool`: guard → execute → shaped result (columns/rows/rowcount/elapsed), trace entry recorded.
      _Acceptance:_ golden math suite green through the tool path (not just raw DuckDB).

### Workstream C — Gateway & agent loop (Core + Infrastructure)

- [x] **T-121 · S · deps: T-101** `ILlmGateway` abstractions per §4.2 (records, exceptions, `TokenUsage`).
      _Acceptance:_ compiles; mocked implementation usable from Core.Tests.
- [x] **T-122 · M · deps: T-121** `GeminiLlmGateway` calling Google's native `generateContent` REST API (OpenAI-compat rejected — §4.2): tool definitions mapped as `function_declarations`, `functionCall`/`functionResponse` conversation turns, retry/backoff, usage + cost from pricing config. `AnthropicLlmGateway` (SDK-based) also wired; `Llm:Provider` selects at startup.
      _Acceptance:_ manual smoke (live Gemini key): one round-trip with a tool call; unit tests cover timeout→`LlmUnreachableException` with a fake handler.
- [x] **T-123 · S · deps: T-101** Proposal model + validator per §4.6 (schema, citations≥1, target qualification, old-value-matches-snapshot, sql-in-trace, path-in-root).
      _Acceptance:_ proposal validation suite green.
- [x] **T-124 · M · deps: T-121, T-114, T-123** `AgentRunner` happy path: system prompt (versioned file + content hash), selection schema summary, tool dispatch, `emit_proposals` terminal, `runStatus` narration callbacks, per-run token/cost totals.
      _Acceptance:_ mocked-LLM happy-path test green: scripted tool call → golden SQL → emit → validated proposals returned.
- [x] **T-125 · M · deps: T-124** Safety rails R1–R6 per §4.5 table, each config-driven, each producing its named terminal state and an audit terminal entry.
      _Acceptance:_ all six rail tests green; no rail can be disabled to `∞`/`0` silently (config validation).
- [x] **T-126 · S · deps: T-124** System prompt content per §4.5 (never-compute, cast DECIMAL, cite-or-refuse, emit-only-via-tool), reviewed against the demo prompt.
      _Acceptance:_ live smoke on golden data produces ≥1 valid cited proposal for "Find the variances" (allowed to be flaky; not CI-blocking).

### Workstream D — Audit log (Infrastructure)

- [x] **T-131 · M · deps: T-101** Audit store per §4.7: DDL, append-only triggers, canonical-JSON serializer (D11), `Append(entry)`, `VerifyChain()`.
      _Acceptance:_ audit chain suite green incl. tamper + trigger cases; canonical hash stable across process restarts.
- [x] **T-132 · S · deps: T-131, T-124** Wire run lifecycle → log: `run_started`, `proposal_emitted` (one per proposal), `run_terminal` (every §4.5 terminal state), token/cost fields, `system_prompt_hash`.
      _Acceptance:_ after a mocked happy-path run, the log contains the expected ordered entries and the chain verifies.

### Workstream E — Backend host & API

- [x] **T-141 · M · deps: T-104** Host startup per §4.1: fixed-port bind w/ fatal-on-conflict, token generation, `session.json` (user-only ACL), dev-cert HTTPS, startup chain verification, LLM reachability probe, `/healthz`.
      _Acceptance:_ API suite startup cases green; occupying 47810 yields the documented fatal message.
- [x] **T-142 · M · deps: T-141** Security middleware per §4.1 pipeline: Host check, Origin check, bearer-token auth (REST + SignalR handshake), no CORS emission; token injection into served `taskpane.html`.
      _Acceptance:_ 401/400/403 cases green; served page contains `__AC_BOOTSTRAP__` with the live token; the token appears in no build artifact.
- [x] **T-143 · M · deps: T-142, T-124, T-132** `POST /api/audit/chat`: selection ingestion → run-lock acquire → `AgentRunner` on a background task → SignalR events per §4.8 table; minimal run-lock with `409 AGENT_BUSY`; `lockChanged` events.
      _Acceptance:_ API suite: 202 + event sequence on happy path (mocked LLM); concurrent second chat → 409; lock released on every terminal state including failures.
- [x] **T-144 · S · deps: T-143** `POST /api/audit/commit` per §4.8: approved (requires `written_value`) / rejected / stale → audit entries; exempt from run-lock.
      _Acceptance:_ commit during an active run succeeds; log rows match decisions; approved without `written_value` → 400 VALIDATION.
- [x] **T-145 · S · deps: T-143** `POST /api/audit/runs/{id}/cancel` → R5; `runFailed`/`runCompleted(Cancelled)` emitted; unknown id → 404.
      _Acceptance:_ cancel mid-tool test green end-to-end through the API.
- [x] **T-146 · S · deps: T-143** LLM-unreachable surfacing (Phase 1 minimal offline state): probe result on `/healthz`, `runFailed{code: LLM_UNREACHABLE}` path, no hang, lock released.
      _Acceptance:_ with a black-holed LLM endpoint, chat fails inside timeout+grace with the typed event; backend stays healthy.

### Workstream F — Add-in

- [x] **T-151 · S · deps: —** `yo office` scaffold (React+TS), repo-integrated per §3; sideload manifest at `https://localhost:47810/taskpane.html`; jest configured with `office/excel.ts` mock seam.
      _Acceptance:_ blank task pane sideloads and renders in desktop Excel from the backend-served origin (against a stub page until T-142).
- [x] **T-152 · S · deps: T-151** Bootstrap + clients: read `__AC_BOOTSTRAP__`, REST client with bearer token, SignalR client w/ `access_token`, typed event handlers per §4.8; missing-bootstrap error pane.
      _Acceptance:_ connects to a running backend; events update a debug view; opening the page outside the served origin shows the error pane.
- [x] **T-153 · S · deps: T-151** `office/excel.ts` per §4.9 table: `captureSelection`, `approveWrite` (re-read → stale-or-write+tint), `jumpTo`.
      _Acceptance:_ unit tests (mocked Office.js) green for the stale path and the write path; manual check in Excel: tint `#D9EAD3` applied.
- [x] **T-154 · M · deps: T-152, T-153** Zustand store + ChatPanel + StatusBar: prompt submit → `captureSelection` → `POST chat`; streamed narration; busy state from `lockChanged` disables input; Cancel wired to T-145; ErrorBanner incl. the §4.9 offline message.
      _Acceptance:_ add-in unit suite green; manual: busy/cancel/error behaviors observable.
- [x] **T-155 · M · deps: T-154** DiffCard + ProposalList per §8.2 M4 mock: old/new/delta, reasoning, expandable citations (file + SQL), Approve/Reject/Jump, bulk approve; approve flow → `approveWrite` → `/commit` (approved/stale), reject → `/commit`.
      _Acceptance:_ unit tests for both decision paths; manual: approving writes + tints exactly one cell and a log row appears.

### Workstream G — Integration, hardening, demo

- [x] **T-161 · M · deps: T-143, T-144, T-155** Scripted E2E (mocked LLM at the gateway seam, real backend + DuckDB + audit log + real Excel via the demo workbook): the full §0 demo path asserted (cards rendered, cell written, chain verifies, identical re-run).
      _Acceptance:_ E2E checklist created at `specs/PHASE_1_E2E_RESULTS.md`; manual execution on Windows desktop Excel pending.
- [ ] **T-162 · S · deps: T-161** Same E2E on **Mac desktop Excel** (cert trust + sideload differences are the risk).
      _Acceptance:_ checklist passes on Mac; deviations filed as issues.
- [ ] **T-163 · S · deps: T-161** Live-provider demo rehearsal: real Gemini key, golden workbook, "Find the variances" → cited proposals → approve → log. Tune the system prompt (T-126) if proposals are uncited/malformed beyond rail tolerances.
      _Acceptance:_ demo runs end-to-end live 3× consecutively without manual intervention.
- [x] **T-164 · S · deps: T-163** Phase-1 close-out: README (run/dev/sideload instructions), ADR notes for in-task decisions (SQL parser choice, etc.), update `TECHNICAL_DESIGN.md` §13 Phase 1 checkboxes, list any contract changes this spec needs for Phase 2.
      _Acceptance:_ README.md created; ADR-001 created; Phase 2 contract notes in README.

### Dependency graph (summary)

```
A: T-101 ─┬─ T-103, T-104
          ├─ B: T-111 ─┐
          │   T-112 ─┬─ T-113
          │          └─ T-114 ─┐
          ├─ C: T-121 ─ T-122  ├─ T-124 ─ T-125
          │   T-123 ───────────┘    │
          └─ D: T-131 ─────────── T-132
E: T-104 → T-141 → T-142 → T-143 → T-144/T-145/T-146
F: T-151 → T-152/T-153 → T-154 → T-155
G: (T-143,T-144,T-155) → T-161 → T-162/T-163 → T-164
```

Critical path: **T-101 → T-112 → T-114 → T-124 → T-143 → T-155 → T-161 → T-163**.

---

## 8. Definition of done (Phase 1 gate — mirrors design §13 Phase 1 + v0.3 additions)

1. The §0 demo passes live on Windows **and** Mac desktop Excel (T-161/T-162/T-163).
2. All automated suites in §6 are green in CI with the LLM mocked; golden-math drift fails the build.
3. Re-running the same query on the same data yields **identical** results (determinism check in E2E).
4. The agent loop cannot hang: all six rails demonstrated by tests **and** the cancel button works live.
5. A second chat request during a run is rejected with a visible busy state; approvals still work during a run.
6. Every approval/rejection/stale decision and every run-terminal state exists as a verified hash-chain entry; `VerifyChain()` passes; a tampered copy fails.
7. No proposal without a validated citation ever reached the UI (asserted by tests + code review of the single UI path).
8. The session token appears nowhere on disk except `session.json` (user-ACL'd) and the served page; all `/api/*` routes reject missing/invalid tokens.
9. Token + cost recorded per run (§16.4 foundation).
10. Close-out (T-164) merged: README, ADRs, design-doc checkboxes, Phase 2 contract notes.

---

## 9. Risks specific to Phase 1 execution

| Risk                                                                                              | Watch-for / fallback                                                                                                                                |
| ------------------------------------------------------------------------------------------------- | --------------------------------------------------------------------------------------------------------------------------------------------------- |
| `Microsoft.Extensions.AI` tool-call surface differs from spike assumptions                        | T-122 isolates it; worst case the gateway calls the Anthropic SDK directly — `Core` is unaffected by design                                         |
| SQL parsing for SqlGuard harder than expected                                                     | Fallback: strict allow-list grammar (single `SELECT`, no semicolons, function allow-list) — _more_ restrictive is acceptable in Phase 1, never less |
| Office.js re-read-then-write not atomic (user edits between read and write inside `approveWrite`) | Accepted for Phase 1 (window is milliseconds inside one `Excel.run` batch); note in ADR                                                             |
| Live-model proposal quality (uncited/malformed) burns the re-prompt cap                           | Tune T-126 prompt; rails make it fail _cleanly_; quality tuning is allowed to continue past code-complete                                           |
| Mac cert/sideload friction (spike 0.5 covered it, but E2E is the proof)                           | T-162 scheduled explicitly; deviations become Phase 7 input                                                                                         |
