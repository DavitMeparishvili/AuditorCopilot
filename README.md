# AuditorCopilot

AI-powered audit assistant — **Propose → Diff → Commit** with hash-chained audit log.

> Full vision, architecture, and implementation plan: **[Auditor Copilot — Technical Design](./TECHNICAL_DESIGN.md)**

Phase 1: Excel task pane, single `update_cell` action, DuckDB math engine, Anthropic LLM.

---

## Requirements

| Tool | Version |
|------|---------|
| .NET | 9.0+ |
| Node.js | 20.9+ |
| npm | 10+ |
| Desktop Excel | Windows or Mac |

---

## One-time setup

```bash
# 1. Trust the dev HTTPS certificate
dotnet dev-certs https --trust

# 2. Set your Anthropic API key (user-secrets, never commits)
dotnet user-secrets set "AUDITORCOPILOT_LLM_APIKEY" "sk-ant-..." \
  --project src/backend/AuditorCopilot.Backend

# 3. Set the engagement root (folder the add-in can read CSVs from)
dotnet user-secrets set "Engagement:RootPath" "C:/path/to/your/engagement/data" \
  --project src/backend/AuditorCopilot.Backend

# 4. Install addin dependencies
cd src/addin && npm install && cd ../..
```

---

## Running the demo

### 1. Generate the golden demo workbook

```bash
dotnet run --project tools/make-golden-workbook
# Writes: tests/fixtures/golden/demo.xlsx
```

### 2. Build the add-in

```bash
cd src/addin && npm run build && cd ../..
# Outputs to: src/backend/AuditorCopilot.Backend/wwwroot/
```

### 3. Start the backend

```bash
dotnet run --project src/backend/AuditorCopilot.Backend
# Listening on https://127.0.0.1:47810
```

### 4. Sideload the manifest in Excel

1. Open Excel → **Insert** → **Add-ins** → **Upload My Add-in**
2. Browse to `src/addin/manifest.xml`
3. The AuditorCopilot task pane opens

### 5. Run the demo

1. Open `tests/fixtures/golden/demo.xlsx`
2. Select the ledger range `A1:D201` on the `Recon` sheet
3. Type **"Find the variances"** in the task pane
4. Review proposals → **Approve** to write + tint cells
5. Check `/healthz` and audit chain

---

## Phase 2 — Reconciliation (multi-file + tie-out)

Phase 2 turns the single-cell loop into real cross-file reconciliation: DuckDB JOINs across
registered files (CSV / XLSX / Parquet), owned fuzzy vendor matching, batch diff cards, bulk
approve/reject, and a post-reconciliation adjusted-balance tie-out. The LLM still never computes —
DuckDB does the math and the `normalize_amount` UDF handles accounting formats.

### Registering source files

In the **Source Documents** panel, click **+ Add file**, paste a *full file path* (WebView2 has no
native file picker in Office), choose its kind (`ledger` / `bank` / `invoice` / `other`), and **Add**.
Files must be under `Engagement:RootPath`. The registry tracks a content hash and shows a ⚠ stale
badge when a file changes on disk — re-register to refresh. (API: `POST/GET/DELETE /api/files`.)

### Running a reconciliation

With at least one `ledger` and one `bank` file registered, prompt e.g.
*"Reconcile the ledger against the bank statement"*. The agent JOINs the files, calls
`find_fuzzy_matches` for non-exact vendor names, and emits batch proposals. Fuzzy-matched cards show
a confidence badge (green ≥ 90%, yellow below). Use **Approve all** (stops on the first stale cell)
or **Reject all**.

### Tie-out

After deciding proposals, the **Reconciliation Tie-Out** card runs an adjusted-balance check:
`ledger + Σ(explained reconciling items) − bank`, ties within `Reconciliation:RoundingTolerance`,
and flags an unexplained difference above `Reconciliation:MaterialityThreshold`. Provide a
working-paper total cell (e.g. `D200`) to verify the WP leg, or **Skip** for an `unverified` result.
(API: `POST /api/reconciliation/tieout`; both tie-out and `/commit` are exempt from the run-lock.)

Phase 2 config keys (defaults shown): `Reconciliation:RoundingTolerance` `0.01`,
`Reconciliation:MaterialityThreshold` (unset = unconfigured), `Reconciliation:CurrencyScale` `2`,
`Matching:FuzzyThreshold` `0.80`, `Files:MaxRegisteredFiles` `50`.

The full demo script is in `specs/PHASE_2_E2E_RESULTS.md`.

---

## Development workflow

```bash
# Run all tests
dotnet test AuditorCopilot.sln
cd src/addin && npm test -- --watchAll=false

# Watch-build the add-in (hot rebuild to wwwroot on save)
cd src/addin && npx vite build --watch

# Run only golden-math tests
dotnet test tests/AuditorCopilot.Infrastructure.Tests
```

---

## Project structure

```
AuditorCopilot/
  src/
    backend/
      AuditorCopilot.Core/         # Domain: agent loop, tools, guards (no ASP.NET deps)
      AuditorCopilot.Infrastructure/ # DuckDB, SQLite audit log, Anthropic gateway
      AuditorCopilot.Backend/      # ASP.NET host: API, SignalR, auth, static assets
    addin/                         # React + TypeScript task pane
  tests/
    AuditorCopilot.Core.Tests/
    AuditorCopilot.Infrastructure.Tests/
    AuditorCopilot.Backend.Tests/
    fixtures/golden/               # ledger.csv, bank.csv, expected_variances.json, demo.xlsx
  tools/
    make-golden-workbook/          # Generates demo.xlsx from fixtures
  specs/
    PHASE_1_CORE_LOOP.md           # Executable spec (this phase)
    PHASE_1_E2E_RESULTS.md         # E2E checklist
  docs/
    ADR-001-sql-guard-parser.md
```

---

## Key endpoints

| Endpoint | Auth | Description |
|----------|------|-------------|
| `GET /healthz` | None | Health check |
| `POST /api/audit/chat` | Bearer | Start an agent run |
| `POST /api/audit/commit` | Bearer | Record approve/reject/stale |
| `POST /api/audit/runs/{id}/cancel` | Bearer | Cancel active run |
| SignalR `/hubs/session` | Bearer (`access_token` param) | Real-time events |

---

## Configuration reference

All keys live in `appsettings.json` / user-secrets. Secrets **never** in committed files.

| Key | Default | Notes |
|-----|---------|-------|
| `Llm:ModelId` | `claude-sonnet-4-6` | Model ID, config not code |
| `Llm:TimeoutSeconds` | `60` | Per-call LLM timeout |
| `Engagement:RootPath` | *(required)* | SqlGuard scope root |
| `Agent:MaxIterations` | `15` | Safety rail R1 |
| `Duck:StatementTimeoutSeconds` | `30` | Safety rail R3 |
| `Audit:DbPath` | `%LOCALAPPDATA%/AuditorCopilot/audit.db` | SQLite audit log |

---

## Phase 2 contract notes

The following contracts are stable and Phase 2 will build on them:

- `ILlmGateway` / `IChatClient` — multi-provider routing plugs in here
- `SqlGuard` allow-list — `read_xlsx`, Parquet added in Phase 2
- `SelectionData` — multi-file reconciliation extends this shape
- `Proposal.action` — `update_cell` only in Phase 1; reconciling-items action type lands in Phase 2
- `Citation.kind = "document"` — reserved in the schema; RAG citations land in Phase 4
