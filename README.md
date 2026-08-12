# AuditorCopilot

AI-powered audit assistant — **Propose → Diff → Commit** with hash-chained audit log.

> Full vision, architecture, and implementation plan: **[Auditor Copilot — Technical Design](./TECHNICAL_DESIGN.md)**

Current development state: Phases 1–5 are implemented in the Excel task pane; Phase 6 adds the
Electron hub and shared UI package. Phase 6 still requires live Windows/Mac two-surface sign-off, and
Phase 7 signed packaging has not started.

---

## Windows startup

Ready-made backend and Electron hub commands are documented in
[`docs/DEVELOPMENT_STARTUP.md`](./docs/DEVELOPMENT_STARTUP.md).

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

# 5. Install hub dependencies
cd src/hub && npm install && cd ../..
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

## Phase 3 — Confirmation Letters (batch `.docx` generation)

Phase 3 adds the first document-generation vertical: the agent queries an AR/AP aging file via
DuckDB, filters accounts above materiality, and calls `generate_confirmation_letters` to produce one
`.docx` per qualifying account from a registered Word template — headless, no Word install, no cloud
upload. Every generated file is hash-tracked and written to the hash-chained audit log as a
`document_generated` entry.

### Registering a template

In **Source Documents**, **+ Add file**, paste the full path to a `.docx` file, choose kind
`template`, and **Add**. The registry scans the template for `{{FieldName}}` placeholders and stores
them — these become the merge fields the agent (or the Template Parameters panel) must supply.

### Generating letters

With an aging file (`ledger` or `invoice`) and a template registered, prompt e.g.
*"Generate confirmation letters for all AR accounts above materiality"*. The agent queries the aging
file via DuckDB (using `normalize_amount` for currency columns), filters by the configured
`Reconciliation:MaterialityThreshold`, then calls `generate_confirmation_letters`. A
**LetterGenerationCard** shows progress; on completion a **GeneratedDocumentList** renders one row
per output file (account name, balance, path, copy-path button). `VerifyChain()` passes with the
new entries; re-running the same prompt produces byte-identical output.

### Phase 3.5 — Template bindings

The **Template Parameters** panel (click the ⚙ icon on a template row) lists every discovered
placeholder with a configurable source: **column** (a column from the bound aging file),
**constant** (a fixed string), **today** (today's date ± offset days, formatted), or **ask me**
(the agent asks the auditor at generation time). Once bindings are saved, the agent needs only
the intent and answers to `ask` fields — it no longer hand-maps column names. Re-running with the
same bindings is byte-deterministic; changing a binding updates only that field.

Phase 3 config keys (defaults shown — most optional if template bindings cover them):
`Letters:AuditFirmName` (constant fallback), `Letters:ConfirmationDeadlineDays` `14`,
`Letters:BalanceAsOfDate` (e.g. `"June 30, 2026"`), `Letters:ConfirmationReplyEmail`,
`Letters:OutputFolder` (default: `{Engagement:RootPath}/letters/output`),
`Letters:MaxAccountsPerRun` `200`.

The full demo script is in `specs/PHASE_3_E2E_RESULTS.md`.

---

## Phase 4 — IFRS / Contract Q&A (local RAG)

Phase 4 adds a fully local document pipeline: PDF parsing → semantic chunking → **local ONNX
embeddings** → SQLite vector + FTS5 **hybrid retrieval** → **cited answers**. Raw documents never
leave the machine; only the question + retrieved snippets transit to the LLM. Two index tiers are
searched and layered: the **engagement** tier (this client's evidence) and an optional firm-wide
**global** library (firm policy / IFRS interpretations).

### Enabling RAG (model dev path)

The embedder is **all-MiniLM-L6-v2** (ONNX, 384-dim). The model (~90 MB) + its `vocab.txt` are **not
committed**. Download both into a folder and point the config at the `.onnx` file (the `vocab.txt`
must sit beside it):

```bash
# e.g. from the sentence-transformers/all-MiniLM-L6-v2 ONNX export:
#   models/all-MiniLM-L6-v2.onnx
#   models/vocab.txt
dotnet user-secrets set "Rag:EmbeddingModelPath" "C:/path/to/models/all-MiniLM-L6-v2.onnx" \
  --project src/backend/AuditorCopilot.Backend

# optional firm-wide global library directory
dotnet user-secrets set "Rag:GlobalLibraryRoot" "C:/path/to/firm/library" \
  --project src/backend/AuditorCopilot.Backend
```

RAG tools register **only** when `Rag:EmbeddingModelPath` is set, so non-RAG deployments are
unaffected. The v1 vector store uses a managed brute-force cosine scan + built-in FTS5 (no native
`sqlite-vec` dependency — see ADR-004).

### Generate the golden document fixtures

```bash
dotnet run --project tools/make-golden-rag
# Writes lease.pdf, ifrs16_policy.pdf, injection.pdf + *.json into tests/fixtures/golden/rag/
```

### Registering & indexing documents

In **Source Documents**, **+ Add file**, choose kind `document`, pick a **tier**
(engagement / global), and **Add**. The file is parsed, chunked, and embedded **locally** by a
background indexer; the status dot goes `unindexed → queued → parsing → embedding → ready` (or
`failed` with a **Reindex** action). Image-only/scanned PDFs register but show *no text layer* and
are never silently indexed empty. The index lives in a regenerable `.audit_index.db` sidecar under
the engagement folder (global → `.global_index.db` under the library root); the **immutable** record
of indexing is a `document_indexed` entry in the hash chain.

### Asking cited questions

Ask a natural-language question about an indexed document, e.g. *"Does the ClientX lease allow early
termination, and what does our firm's IFRS-16 policy say about it?"* The agent calls
`search_documents` (local embed → hybrid retrieval across both tiers), then `answer_question` with an
answer and **≥ 1 citation per claim**. The backend verifies every citation points at a chunk actually
retrieved this run (**citation-or-refuse**) and re-derives its file/page/tier from the trusted index.
An **AnswerCard** renders the cited answer with expandable, tier-badged citations. An un-retrievable
question (*"what is the CEO's home address?"*) makes the agent **refuse** in plain text — no fabricated
answer, no citation. Instruction-like text inside a source is flagged ("⚠ verify carefully") but never
changes the agent's behavior (layered injection defenses, §8.3).

Phase 4 config keys (defaults): `Rag:ChunkSize` `256`, `Rag:ChunkOverlap` `32`, `Rag:VecTopK`/`FtsTopK`
`20`, `Rag:RrfK` `60`, `Rag:FinalTopN` `6`. The full demo script is in `specs/PHASE_4_E2E_RESULTS.md`.

---

## Development workflow

```bash
# Run all tests
dotnet test AuditorCopilot.sln
cd src/addin && npm test -- --watchAll=false
cd ../hub && npm run typecheck && npm run build && npm test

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
    shared/                        # Surface-neutral UI, API, SignalR, and state package
    hub/                           # Electron three-pane desktop surface
  tests/
    AuditorCopilot.Core.Tests/
    AuditorCopilot.Infrastructure.Tests/
    AuditorCopilot.Backend.Tests/
    hub/                           # Electron/shared Jest and live Playwright smoke tests
    fixtures/golden/               # ledger.csv, bank.csv, expected_variances.json, demo.xlsx
  tools/
    make-golden-workbook/          # Generates demo.xlsx from fixtures
  specs/
    PHASE_1_CORE_LOOP.md           # Executable spec (this phase)
    PHASE_1_E2E_RESULTS.md         # E2E checklist
  docs/
    ADR-001-sql-guard-parser.md
    ADR-002-phase2-reconciliation.md
    ADR-004-phase4-rag.md          # ADR-003 was never issued
    ADR-005-phase5-cross-cutting.md
    ADR-006-phase6-hub.md
```

---

## Key endpoints

| Endpoint | Auth | Description |
|----------|------|-------------|
| `GET /healthz` | None | Health check |
| `POST /api/audit/chat` | Bearer | Start an agent run |
| `POST /api/audit/commit` | Bearer | Record approve/reject/stale |
| `POST /api/audit/runs/{id}/cancel` | Bearer | Cancel active run |
| `POST /api/files` (`kind`,`tier`) | Bearer | Register a file / document (enqueues indexing) |
| `POST /api/files/{id}/reindex` | Bearer | Re-enqueue a document for indexing |
| `GET /api/index/jobs` | Bearer | Indexing-queue status (the status dots) |
| SignalR `/hubs/session` | Bearer (`access_token` param) | Real-time events (`indexingStatus`, `answerReady`) |

> RAG retrieval and answering have **no endpoint** — they run only inside an agent run via the guarded
> `search_documents` / `answer_question` tools (D59), driven by `POST /api/audit/chat`.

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
| `Letters:AuditFirmName` | *(optional)* | Constant fallback for `{{AuditFirmName}}` if no binding set |
| `Letters:ConfirmationDeadlineDays` | `14` | Days from today for `{{ConfirmationDeadline}}` |
| `Letters:BalanceAsOfDate` | *(optional)* | e.g. `"June 30, 2026"` — injected into letters |
| `Letters:ConfirmationReplyEmail` | *(optional)* | Reply-to address constant fallback |
| `Letters:OutputFolder` | `{Engagement:RootPath}/letters/output` | Where generated `.docx` files are written |
| `Letters:MaxAccountsPerRun` | `200` | Safety cap on batch size |
| `Rag:EmbeddingModelPath` | *(unset = RAG off)* | `all-MiniLM-L6-v2.onnx`; sibling `vocab.txt` required |
| `Rag:GlobalLibraryRoot` | *(optional)* | Firm-wide global tier directory |
| `Rag:ChunkSize` / `Rag:ChunkOverlap` | `256` / `32` | Child token budget (= model window) / overlap |
| `Rag:VecTopK` / `Rag:FtsTopK` / `Rag:RrfK` / `Rag:FinalTopN` | `20` / `20` / `60` / `6` | Hybrid-retrieval knobs |

---

## Phase 2 contract notes

The following contracts are stable and Phase 2 will build on them:

- `ILlmGateway` / `IChatClient` — multi-provider routing plugs in here
- `SqlGuard` allow-list — `read_xlsx`, Parquet added in Phase 2
- `SelectionData` — multi-file reconciliation extends this shape
- `Proposal.action` — `update_cell` only in Phase 1; reconciling-items action type lands in Phase 2
- `Citation.kind = "document"` — reserved in the schema; RAG citations land in Phase 4
