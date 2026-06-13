# Phase 2 Spec — Vertical A: Reconciliation

> Executable specification for **Phase 2** of `TECHNICAL_DESIGN.md` (v0.3, §13 Phase 2).
> Extends the Phase 1 single-cell loop into real multi-file reconciliation: cross-file DuckDB JOINs,
> fuzzy vendor matching, batch diff cards, and a post-reconciliation adjusted-balance tie-out.

**Parent design:** `../TECHNICAL_DESIGN.md` — §6.5, §6.10, §6.11, §8.2 (M1–M6), §16.1
**Predecessor spec:** `PHASE_1_CORE_LOOP.md` — all Phase 1 DoD items must be green before starting here
**Status:** Ready for execution (blocked only by Phase 1 close-out — T-164)
**Date:** 2026-06-13

---

## 0. The demo that defines "done"

Register two files (ledger.csv + bank.csv) in the add-in's source panel →
type *"Reconcile the ledger against the bank statement"* →
agent JOINs both files via DuckDB (LLM never computes), calls fuzzy matching on vendor names →
batch diff cards render with delta + confidence score on each fuzzy-matched card →
**Approve All** → all cells write sequentially + tint → N hash-chained audit-log rows →
**Run Tie-Out** → tie-out card shows "Reconciliation ties. Unexplained: $0.00 ✓";
re-running with a planted $500 unexplained difference shows the red above-materiality flag.

Everything in this spec exists to make that demo true, testable, and not a prototype.

---

## 1. Scope

### 1.1 In scope (Phase 2)

| Area | Deliverable |
|---|---|
| Source-document registry | SQLite table; register/list/remove files; path-canonical; staleness via content hash |
| Multi-file DuckDB | `read_xlsx`, `read_parquet` added to SqlGuard allow-list; multi-source JOINs; column schema at registration |
| Accounting-format normalization | Full pass: parentheses→negative, thousand separators, locale decimal mark, footer rows, `NormalizationReport` |
| Fuzzy matching | `FuzzyMatcher` (token-set Jaccard, owned, no external lib); `FindFuzzyMatchesTool`; confidence in citations |
| Batch proposals | N proposals from one run; confidence badge on diff cards; jump-to-row |
| Bulk approve / reject | Client-side sequential iteration; stale-on-N stops; "Approving N/M…" progress |
| Post-reconciliation tie-out | `TieOutEngine` per §8.2 M6: adjusted-balance arithmetic, rounding tolerance, materiality flag, WP-leg |
| Add-in | SourceDocumentList panel; TieOutCard; `captureWpTotal`; jump-to-row extension |
| New API | `POST/GET/DELETE /api/files`; `POST /api/reconciliation/tieout` |
| Tests | Normalization suite, SqlGuard additions, golden multi-file math, FuzzyMatcher fixture, TieOutEngine, registry API, bulk-approve add-in, E2E |

### 1.2 Prerequisites (from Phase 1 — all DoD items must be green)

| Phase 1 output | What Phase 2 builds on |
|---|---|
| T-111 `SqlGuard` | Extended in T-212 for multi-file functions and JOINs |
| T-112 DuckDB factory | Extended with UDF registration and `read_xlsx` |
| T-113 `SelectionLoader` | Normalization pass upgraded to full `AccountingFormatNormalizer` |
| T-114 `ExecuteLedgerQueryTool` | Unchanged; new `FindFuzzyMatchesTool` added alongside |
| T-124/T-125 `AgentRunner` + rails | Unchanged; Phase 2 system prompt (`-v2`) added |
| T-131/T-132 Audit log | `source_files` DDL migration added in T-202 |
| T-141–T-146 API host + security | New controllers mount onto the same host |
| T-151–T-155 Add-in | Extended with new panels and components |
| T-161–T-164 Close-out | README, ADRs, Phase 2 contract notes exist |

### 1.3 Explicitly out of scope (do not build, even if tempting)

- OpenXML / Word generation (Phase 3)
- RAG, embeddings, vector store (Phase 4)
- Skills registry, model switcher, agent-vs-chat toggle, PII masking, OS-keychain key storage (Phase 5)
- Electron hub, login items, attach-or-spawn (Phase 6)
- Installers, signing, auto-update (Phase 7)
- Batch `/commit` server endpoint (client loops over individual commits — D27)
- Auto-detect currency scale from data (Phase 2 uses config — D23)
- Full reconciling-item schema with typed categories (deposits in transit, outstanding checks) — D28 simplification
- Multi-operator concurrency / team sharing (Release 3)

---

## 2. Fixed decisions for Phase 2 (do not re-litigate during execution)

| # | Decision | Rationale / source |
|---|---|---|
| D21 | Registry stored as `source_files` table in the existing `audit.db` | Single-file benefit; no new dependency; versioned migration |
| D22 | Fuzzy algorithm: token-set Jaccard similarity; owned implementation, no external library; threshold 0.80 configurable | §3.6 — fuzzy matching is non-deterministic; confidence must surface; avoids unreviewed dependency |
| D23 | Currency scale: `Reconciliation:CurrencyScale` (int, default 2); no auto-detect in Phase 2 | §8.2 M2 — currency-aware `DECIMAL(28,N)`; auto-detect is post-v1 |
| D24 | Rounding tolerance: `Reconciliation:RoundingTolerance` (decimal, default 0.01); materiality: `Reconciliation:MaterialityThreshold` (nullable decimal — absent = "unconfigured", not fatal) | §8.2 M6 — two separate thresholds |
| D25 | Excel closed at tie-out time → `wp_status: "unverified"`; arithmetic on ledger + bank legs still runs; not a fatal failure | §8.2 M6 / §6.10 "unverified" path |
| D26 | SqlGuard allow-list adds `read_xlsx`, `read_parquet`; explicitly rejects `read_json`, `read_json_auto` (not needed, reduces surface) | Extends T-111 without weakening it |
| D27 | Bulk approve = client-side sequential loop over individual `/commit` calls; no batch server endpoint | Avoids server-side atomicity question; 20–50 proposals is tolerable at <100 ms/call |
| D28 | Tie-out "explained" = Σ `(decimal(new_value) − decimal(old_value))` for all approved proposals in the run | Practical Phase 2 approximation; full typed reconciling-item schema (deposits-in-transit, outstanding-checks categories) is Release 2 |
| D29 | Fuzzy proposals use `value_kind: "value"` (same as exact proposals); confidence and `matched_on` field appear in the citation block, not the top-level proposal | §4.6 schema is backward-compatible |

---

## 3. Repository layout (additions to Phase 1)

```
AuditorCopilot/
  specs/
    PHASE_1_CORE_LOOP.md
    PHASE_2_RECONCILIATION.md    ← this file
  src/
    backend/
      AuditorCopilot.Core/
        Matching/
          FuzzyMatcher.cs              ← token-set Jaccard; §4.5
          TokenNormalizer.cs           ← lowercase + split helper
          FuzzyMatchResult.cs
        Reconciliation/
          TieOutEngine.cs              ← §8.2 M6 arithmetic; §4.7
          TieOutResult.cs
          TieOutConfig.cs
          ApprovedProposalSummary.cs   ← (old_value, new_value) view over audit log
        Normalization/
          AccountingFormatNormalizer.cs  ← full normalization pass; §4.2
          NormalizationOptions.cs
          NormalizationReport.cs
        Tools/
          FindFuzzyMatchesTool.cs      ← wraps FuzzyMatcher; §4.5
          ExecuteLedgerQueryTool.cs    ← unchanged from Phase 1
        Prompts/
          agent-system.md             ← Phase 1 prompt (unchanged)
          agent-system-v2.md          ← Phase 2 additions; §4.10
      AuditorCopilot.Infrastructure/
        Files/
          SourceFileRegistry.cs       ← SQLite CRUD + hash; §4.1
          FileHasher.cs               ← SHA-256 of file content
          SchemaInspector.cs          ← DESCRIBE query → column list
      AuditorCopilot.Backend/
        Controllers/
          FilesController.cs          ← POST/GET/DELETE /api/files; §4.8
          ReconciliationController.cs ← POST /api/reconciliation/tieout; §4.8
  tests/
    AuditorCopilot.Core.Tests/
      Matching/                       ← FuzzyMatcher tests
      Reconciliation/                 ← TieOutEngine tests
      Normalization/                  ← AccountingFormatNormalizer tests
    AuditorCopilot.Infrastructure.Tests/
      Files/                          ← SourceFileRegistry tests
    AuditorCopilot.Backend.Tests/
      (FilesController + ReconciliationController cases added to existing WebApplicationFactory suite)
    fixtures/
      golden/
        ledger.csv                   (existing — minor extension: one extra EU-decimal row)
        bank.csv                     (existing)
        ledger.xlsx                  (generated from ledger.csv for read_xlsx tests)
        expected_variances.json      (existing)
        accounting_formats/
          mixed_formats.csv          ← 30 mixed-format rows; §5
          expected_parsed.csv        ← expected normalized decimals (NULL for footer/unparseable)
        fuzzy/
          invoice_names.csv          ← 20 invoice vendor names with variations/typos
          ledger_names.csv           ← ledger counterparts
          expected_matches.json      ← 15 above-threshold matches + 5 non-matches; §5
        tieout/
          tieout_pass.json           ← ledger=bank, explained=0 → ties
          tieout_reconciling.json    ← ledger≠bank, explained delta bridges gap → ties
          tieout_fail.json           ← unexplained $100 above materiality($50) → flags
```

Dependency rule unchanged: `Backend → Infrastructure → Core`. `Core` still has zero ASP.NET refs.

---

## 4. Component specifications

### 4.1 Source-document registry (`Infrastructure/Files/SourceFileRegistry`)

**DDL migration** (applied on startup after Phase 1 chain verification, versioned with a `schema_migrations` table):

```sql
CREATE TABLE IF NOT EXISTS source_files (
  id              TEXT PRIMARY KEY,      -- UUID v4
  engagement_root TEXT NOT NULL,         -- canonical path (same root as SqlGuard)
  file_path       TEXT NOT NULL UNIQUE,  -- canonical full path (Path.GetFullPath)
  file_name       TEXT NOT NULL,
  file_hash       TEXT NOT NULL,         -- SHA-256 hex of file bytes at register time
  schema_json     TEXT,                  -- JSON array of {name, duckdb_type} from DESCRIBE
  kind            TEXT NOT NULL,         -- 'ledger' | 'bank' | 'invoice' | 'other'
  added_at        TEXT NOT NULL,         -- ISO-8601 UTC
  last_seen       TEXT NOT NULL          -- updated on each use (registration or re-register)
);

CREATE TABLE IF NOT EXISTS schema_migrations (
  version INTEGER PRIMARY KEY,
  applied_at TEXT NOT NULL
);
```

**Staleness:** on `List()`, `FileHasher` re-hashes each file at call time; if hash differs from stored hash, the row gets `is_stale: true` in the response. Hash is **not** written back automatically — the auditor explicitly re-registers to refresh.

**`Register(filePath, kind)` logic:**
1. `Path.GetFullPath(filePath)` — reject if not under engagement root (same canonicalization as `SqlGuard`, §8.2 M1).
2. Compute SHA-256.
3. Run `SchemaInspector.Describe(filePath)` — a DuckDB `DESCRIBE SELECT * FROM read_csv_auto(path) LIMIT 0` (or `read_xlsx`/`read_parquet` depending on extension). Stores column names + DuckDB types as JSON.
4. Upsert on `file_path` conflict: update `file_hash`, `schema_json`, `last_seen`, `kind`.

**Operations surfaced to `FilesController` (§4.8):** `Register`, `List`, `Remove(id)`.

The agent's system prompt receives a **registered-file summary** built from `List()` at run start: file name, kind, canonical path, column schema, row count (from `SELECT COUNT(*) …` on register, cached). This replaces the vague "engagement root" description the Phase 1 prompt had — the model gets exact paths and column names.

### 4.2 Accounting-format normalization (`Core/Normalization`)

**Full normalization pass** supersedes Phase 1's best-effort 90% heuristic for file-path reads. `SelectionLoader` is also updated to use the same normalizer for consistency.

```csharp
public sealed class AccountingFormatNormalizer
{
    // Returns a NormalizeResult: (decimal? Value, bool WasNormalized, string? FailureReason)
    public NormalizeResult TryNormalize(string raw, NormalizationOptions opts)
    {
        // Step 1: trim whitespace; strip leading/trailing currency symbols
        //         (configurable set: $, £, €, ¥, CHF, etc.)
        // Step 2: accounting brackets → negative
        //         "(1,234.56)" → "-1234.56";  "(500)" → "-500"
        //         handle "(  500  )" with internal whitespace
        // Step 3: auto-detect decimal mark if opts.DecimalMark is null:
        //         - if both '.' and ',' present: rightmost occurrence is decimal mark,
        //           the other is the thousands separator
        //         - if only ',' present and it appears exactly once: decimal mark
        //         - if only '.' present and it appears exactly once: decimal mark
        //         - ambiguous (multiple ',' or multiple '.'): return Failed("ambiguous format")
        //           and include a sample in NormalizationReport.FailedSamples
        // Step 4: strip thousands separators (the non-decimal-mark character)
        // Step 5: strip trailing '%' if opts.AllowPercent (rates/ratios, not monetary)
        // Step 6: decimal.TryParse(result, NumberStyles.Number, CultureInfo.InvariantCulture)
        //         → decimal value, or Failed(reason)
    }
}

public sealed record NormalizationOptions(
    char? DecimalMark,      // null = auto-detect
    bool  AllowPercent,
    IReadOnlySet<string> CurrencySymbols);

public sealed record NormalizationReport(
    string ColumnName,
    int TotalRows,
    int ParsedCount,
    int FailedCount,
    IReadOnlyList<string> FailedSamples);   // capped at 5
```

**Footer/subtotal row detection** (applied before normalization):
- A row is a footer candidate if the amount-column raw value matches `/^(total|grand total|subtotal|sum|balance)/i`
  OR all string columns in the row are empty while the amount column is non-null.
- Excluded rows counted separately in `NormalizationReport`; never silently dropped.

**Integration with DuckDB file reads:**
- For registered-file reads (CSV/XLSX): normalization runs as a **DuckDB user-defined function (UDF)** registered on the connection. DuckDB loads the raw string column; the UDF runs the C# normalizer per cell and returns a `DECIMAL(28, N)` (N from `Reconciliation:CurrencyScale`). Unparseable cells → `NULL` + count incremented in the report returned alongside the query result.
- For in-memory `selected_range` (SelectionLoader): same normalizer called in the typing heuristic path; replaces the Phase 1 best-effort branch.

The `NormalizationReport` is returned to the agent alongside the `execute_ledger_query` result so it can narrate unparseable rows in its reasoning.

### 4.3 `SqlGuard` extensions (`Core` — extends T-111)

Changes to `SqlGuard.ValidateAndRewrite` (all existing Phase 1 rules remain, adding):

1. **Allowed table functions** (replace Phase 1's strict `read_csv_auto`/`read_csv` only):
   - **Add:** `read_xlsx`, `read_parquet`
   - **Add to reject list explicitly:** `read_json`, `read_json_auto`, `httpfs`, `aws`, `azure`
   - `read_xlsx` argument parsing: first positional arg is the path; optional named `sheet` arg is a string (not a path — no canonicalization needed).

2. **Multi-source JOINs:** allow `JOIN` clauses and CTEs (`WITH`) in the single SELECT. The path-canonicalization pass walks every table-function call in the parse tree, not just the top-level FROM clause.

3. **Path extraction from new functions:** `read_xlsx(path, ...)` — first positional arg; `read_parquet(path)` — same. The existing `read_csv_auto(path)` extraction unchanged.

4. All other rules unchanged: SELECT-only, no DML/DDL, no `ATTACH`/`INSTALL`/`LOAD`/`COPY`/`PRAGMA`/`SET`, engagement-root canonicalization (with `Path.DirectorySeparatorChar` suffix check), result row cap, read-only connection.

**Backward compatibility:** all Phase 1 `SqlGuard` test cases must still pass — T-212 acceptance requires running the Phase 1 suite with no regressions.

### 4.4 Multi-file DuckDB queries

**`SchemaInspector.Describe(filePath)`** — called at file registration:
```csharp
// Runs through SqlGuard (path-validated) on a temporary read-only DuckDB connection.
// Query: SELECT * FROM read_csv_auto('{path}') LIMIT 0
// Then: DESCRIBE on the result → [{column_name, column_type}, ...]
// For .xlsx: read_xlsx('{path}') LIMIT 0
// For .parquet: read_parquet('{path}') LIMIT 0
// Result stored as schema_json in source_files.
```

**Registered-file summary block** (injected into the agent system prompt at run start):
```
Registered files for this engagement:
- ledger.csv [kind: ledger] path: "M:\Audits\ClientX\ledger.csv"
  Columns: date (VARCHAR), reference (VARCHAR), vendor (VARCHAR), amount (DECIMAL)
  ~200 rows
- bank.csv [kind: bank] path: "M:\Audits\ClientX\bank.csv"
  Columns: date (VARCHAR), ref (VARCHAR), payee (VARCHAR), amount (DECIMAL)
  ~195 rows
```

The model uses the exact canonical paths from this block in its SQL — it no longer has to guess paths from the engagement root.

**DuckDB normalization UDF registration** — added to `DuckDbConnectionFactory` in Phase 2:
```csharp
// Called once per new DuckDB connection (before any query):
connection.RegisterScalarFunction<string, decimal?>(
    "normalize_amount",
    (raw) => _normalizer.TryNormalize(raw, _opts).Value);
// The LLM is instructed to wrap raw amount columns: normalize_amount(raw_col) AS amount
// The system prompt includes this instruction alongside the file summary.
```

### 4.5 `FuzzyMatcher` + `FindFuzzyMatchesTool`

**Algorithm:** token-set Jaccard similarity (no external library).

```csharp
public sealed class FuzzyMatcher
{
    // Tokenize: lowercase, split on /[^a-z0-9]+/, remove empty tokens
    private static IReadOnlySet<string> Tokenize(string s) { ... }

    // Jaccard: |intersection| / |union| of token sets → [0.0, 1.0]
    public double Score(string a, string b)
    {
        var ta = Tokenize(a); var tb = Tokenize(b);
        if (ta.Count == 0 && tb.Count == 0) return 1.0;
        if (ta.Count == 0 || tb.Count == 0) return 0.0;
        int intersection = ta.Count(t => tb.Contains(t));
        int union = ta.Count + tb.Count - intersection;
        return (double)intersection / union;
    }

    // For each queryItem: find best-scoring candidate above threshold.
    // Returns one FuzzyMatchResult per query item (matched or not).
    public IReadOnlyList<FuzzyMatchResult> Match(
        IReadOnlyList<string> query,
        IReadOnlyList<string> candidates,
        double threshold)
    {
        return query.Select(q => {
            var best = candidates
                .Select(c => (candidate: c, score: Score(q, c)))
                .OrderByDescending(x => x.score)
                .FirstOrDefault();
            return new FuzzyMatchResult(q, best.candidate, best.score,
                                        best.score >= threshold);
        }).ToList();
    }
}

public sealed record FuzzyMatchResult(
    string QueryValue,
    string? MatchedValue,
    double Confidence,
    bool IsAboveThreshold);
```

**`FindFuzzyMatchesTool` args:** `query_values: string[]`, `candidate_values: string[]`, `threshold: double?` (null → `Matching:FuzzyThreshold` config default). **Input cap:** max 1,000 items per list in Phase 2 (log a warning if exceeded, do not fail — §9 risk). Returns: `matches[]` (all results, both above and below threshold) + `unmatched_count` (below threshold).

**The tool is deterministic** — same inputs always produce the same score. No LLM involvement in scoring. Every call is recorded in the run trace.

**Proposals from fuzzy matches** carry `match_confidence` in the citation:
```jsonc
{
  "kind": "data",
  "file": "invoice_list.csv",
  "full_path": "...",
  "sql": "SELECT ... WHERE vendor = 'Acme Corp'",
  "row_range": "row 47",
  "match_confidence": 0.87,
  "matched_on": "vendor"
}
```

The diff card renders a **confidence badge**: yellow `87% match` for confidence < 0.90, green `95% match` for ≥ 0.90. The agent is instructed: never emit a fuzzy proposal below the configured threshold.

### 4.6 Batch proposals

**No change to the `Proposal` schema** — `emit_proposals` already accepts `Proposal[]` (Phase 1 defined the array; Phase 2 exercises it with N > 1 for the first time).

**`old_value` snapshot binding for batch:** at run start, the backend builds a **selection snapshot** (map of fully-qualified cell → value at capture time). Every proposal's `old_value` is validated against this snapshot before the proposal reaches the UI — unchanged from Phase 1 (§4.6 validation), now applied to batches of N.

**`value_kind: "formula"` proposals** — still defined in schema but **not emitted** in Phase 2 reconciliation context. The guard rejects formula proposals if they appear (Phase 2 writes values only).

### 4.7 Post-reconciliation tie-out (`Core/Reconciliation/TieOutEngine`)

Implements §8.2 Mechanism 6 — adjusted-balance arithmetic:

```csharp
public sealed class TieOutEngine
{
    public async Task<TieOutResult> RunAsync(
        string ledgerPath,
        string bankPath,
        IReadOnlyList<ApprovedProposalSummary> approvedProposals,
        decimal? workingPaperTotal,   // null if Excel not open (D25)
        TieOutConfig config)
    {
        // Both queries run through SqlGuard (read-only, path-scoped)
        var ledgerTotal = await _duck.RunDecimalQueryAsync(
            $"SELECT SUM(normalize_amount(amount)) FROM read_csv_auto('{ledgerPath}')");
        var bankTotal = await _duck.RunDecimalQueryAsync(
            $"SELECT SUM(normalize_amount(amount)) FROM read_csv_auto('{bankPath}')");

        // D28: explained = Σ (new_value − old_value) for all approved proposals in the run
        var explained = approvedProposals
            .Sum(p => decimal.Parse(p.NewValue) - decimal.Parse(p.OldValue));

        var unexplained = ledgerTotal + explained - bankTotal;

        var wpStatus = workingPaperTotal.HasValue
            ? (Math.Abs(workingPaperTotal.Value - ledgerTotal) <= config.RoundingTolerance
               ? "verified" : "mismatch")
            : "unverified";                   // D25

        return new TieOutResult {
            LedgerTotal              = ledgerTotal,
            BankTotal                = bankTotal,
            Explained                = explained,
            Unexplained              = unexplained,
            ArithmeticTiesOut        = Math.Abs(unexplained) <= config.RoundingTolerance,
            WpTotal                  = workingPaperTotal,
            WpStatus                 = wpStatus,
            UnexplainedAboveMateriality =
                config.MaterialityThreshold.HasValue &&
                Math.Abs(unexplained) > config.MaterialityThreshold.Value,
            MaterialityStatus        = config.MaterialityThreshold.HasValue
                                       ? "configured" : "unconfigured"
        };
    }
}
```

**`ApprovedProposalSummary`** is a lightweight read from the audit log for a given `run_id`: only `old_value` and `new_value` fields (no full proposal graph). Computed server-side before calling `TieOutEngine`.

**Tie-out does not hold the run-lock** — it is a deterministic arithmetic check, not an agent run. Like `/commit`, it is exempt (§16.1).

**Audit log entry:** a `run_tie_out` entry type is appended after each tie-out invocation: `run_id`, `arithmetic_ties_out`, `unexplained`, `above_materiality`, `wp_status`, `ledger_path`, `bank_path`. It participates in the hash chain like all entries.

### 4.8 New API endpoints

**`POST /api/files`** — register a source file

```jsonc
// request
{ "file_path": "C:\\Audits\\ClientX\\ledger.csv", "kind": "ledger" }

// 200 — success
{ "id": "uuid",
  "file_name": "ledger.csv",
  "file_hash": "abc123...",
  "schema_columns": [{"name": "date","type": "VARCHAR"}, {"name": "amount","type": "DECIMAL"}] }

// 400 — path outside engagement root
{ "error": { "code": "VALIDATION", "message": "Path outside engagement root." } }

// 400 — file not found on disk
{ "error": { "code": "VALIDATION", "message": "File not found." } }
```

Emits SignalR `fileRegistered { file }`.

**`GET /api/files`** — list registered files (with live staleness check)

```jsonc
// 200
{ "files": [{
    "id": "uuid", "file_name": "ledger.csv", "kind": "ledger",
    "file_path": "...", "is_stale": false,
    "schema_columns": [...], "added_at": "2026-06-13T09:00:00Z"
}] }
```

**`DELETE /api/files/{id}`** — remove from registry (file on disk untouched)

```
204 No Content
404 Not Found
```

Emits SignalR `fileRemoved { id }`.

**`POST /api/reconciliation/tieout`** — run adjusted-balance tie-out

```jsonc
// request
{ "run_id": "uuid",
  "ledger_file_id": "uuid",
  "bank_file_id": "uuid",
  "wp_total": "47250.00"   // optional; omit or null if Excel closed (D25)
}

// 200
{ "arithmetic_ties_out": true,
  "ledger_total": "47250.00",
  "bank_total": "47250.00",
  "explained": "0.00",
  "unexplained": "0.00",
  "wp_status": "verified",
  "wp_total": "47250.00",
  "unexplained_above_materiality": false,
  "materiality_status": "configured"
}

// 404 if run_id not found
// 400 if ledger_file_id or bank_file_id not in registry
```

Emits SignalR `tieoutCompleted { runId, result }`.

**New SignalR events (server → client):**

| Event | Payload | When |
|---|---|---|
| `fileRegistered` | `{ file }` | `POST /api/files` succeeds |
| `fileRemoved` | `{ id }` | `DELETE /api/files/{id}` succeeds |
| `tieoutCompleted` | `{ runId, result: TieOutResult }` | `POST /api/reconciliation/tieout` resolves |

### 4.9 Add-in changes

**New panel: `SourceDocumentList`** (inserted between `StatusBar` and `ChatPanel` in the pane layout):

```
┌──────────────────────────────────────────┐
│  Source Documents                        │
│  ● ledger.csv  [ledger]  ✓ fresh    [✕]  │
│  ● bank.csv    [bank]    ⚠ stale    [✕]  │
│  [+ Add file ▾]                          │
└──────────────────────────────────────────┘
```

- Status dot: green = fresh, yellow = stale, gray = not yet checked.
- **"+ Add file"** expands an inline form: `<input type="text" placeholder="Full file path…" />` + `<select>` for kind. WebView2 has no native file-picker in Office.js context; path is typed/pasted. Submits `POST /api/files`.
- "✕" per row → `DELETE /api/files/{id}` with a confirmation prompt.
- Updates via `fileRegistered`/`fileRemoved` SignalR events (no polling).

**`office/excel.ts` addition — `captureWpTotal`:**

```ts
export async function captureWpTotal(cellRef: string): Promise<string | null> {
  return Excel.run(async (ctx) => {
    const cell = ctx.workbook.getActiveWorksheet().getRange(cellRef)
    cell.load('values')
    await ctx.sync()
    const v = cell.values[0][0]
    return v != null ? String(v) : null
  })
}
```

**`jumpTo` extension** (extends Phase 1 `jumpTo(target: {workbook, sheet, cell})`):
- Accept `rowNumber?: number` alongside `cell?: string`.
- If `rowNumber` provided: construct range as `A{rowNumber}:{lastUsedCol}{rowNumber}` and call `range.select()`.
- `lastUsedCol` comes from the captured selection's column mapping (already stored in the run context).

**`TieOutCard` component** (appears in the pane after bulk approve completes):

```
┌─────────────────────────────────────────────────┐
│  Reconciliation Tie-Out                         │
│                                                 │
│  Ledger:       $47,250.00                       │
│  Bank:         $47,250.00                       │
│  Explained:        $0.00                        │
│  Unexplained:      $0.00  ✓                     │
│                                                 │
│  Working paper:  verified  ($47,250.00)         │
│                      ── or ──                   │
│  Working paper:  [unverified — Excel closed]    │
│                      ── or ──                   │
│  Working paper:  ⚠ mismatch                     │
│                      ── or ──                   │
│  ⛔ Unexplained $500.00 ABOVE MATERIALITY       │
│                                                 │
│  [Run Tie-Out]                                  │
└─────────────────────────────────────────────────┘
```

"Run Tie-Out" click flow:
1. Modal: "Enter the working-paper total cell (e.g. D120), or skip." with a text input + [Run] + [Skip].
2. If a cell ref provided: `captureWpTotal(cellRef)` → `wp_total` in the request body.
3. If skipped: `wp_total` omitted → `wp_status: "unverified"` in response (D25).
4. `POST /api/reconciliation/tieout` → response updates the card.

**Bulk approve / reject buttons** (added to `ProposalList`):

```
[Approve All ↵]    [Reject All Esc]
Approving 3 / 7…    ← visible during iteration
```

Bulk approve implementation (client-side sequential — D27):
```ts
for (const proposal of pendingProposals) {
  const result = await approveWrite(proposal)
  if (result.stale) {
    // mark that card stale, surface it, STOP — do not continue to remaining proposals
    break
  }
  await commitDecision(proposal.proposal_id, 'approved', result.written)
  setProgress(approved++, total)
}
```
Bulk reject: loop `commitDecision(id, 'rejected')` for each; no `approveWrite` call; no break-on-stale.

**Confidence badge** on `DiffCard` (new):
```tsx
{citation.match_confidence && (
  <span className={citation.match_confidence >= 0.90 ? 'badge-green' : 'badge-yellow'}>
    {Math.round(citation.match_confidence * 100)}% match
  </span>
)}
```

### 4.10 System prompt v2 (`Core/Prompts/agent-system-v2.md`)

Phase 2 system prompt extends Phase 1's with these additions (content-hashed into audit log entries, same as Phase 1):

**Registered-files block** (filled at run time via template substitution):
```
{{registeredFilesSummary}}
```

**Multi-file SQL instructions:**
```
To query registered files, use read_csv_auto(path), read_xlsx(path, sheet='SheetName'),
or read_parquet(path) in SQL. Join across files using standard SQL JOINs or CTEs.
Always wrap amount columns: normalize_amount(raw_amount_column) AS amount.
```

**Fuzzy matching instructions:**
```
When vendor names, payees, or references don't exactly match across files, call
find_fuzzy_matches with the relevant columns. Include match_confidence in the citation
for every fuzzy-matched proposal. Never emit a fuzzy proposal below the configured threshold.
```

**Tie-out note:**
```
After emitting reconciliation proposals, inform the user that they can run a tie-out
once all proposals are decided by clicking "Run Tie-Out" in the panel.
```

All Phase 1 instructions unchanged: never compute, `CAST(... AS DECIMAL(28,N))`, cite-or-refuse, emit only via `emit_proposals`.

### 4.11 Configuration additions (Phase 2)

| Key | Default | Notes |
|---|---|---|
| `Reconciliation:RoundingTolerance` | `0.01` | D24 — arithmetic identity threshold |
| `Reconciliation:MaterialityThreshold` | — (nullable) | D24 — absent = "unconfigured"; negative value → fatal |
| `Reconciliation:CurrencyScale` | `2` | D23 — N in `DECIMAL(28,N)` |
| `Matching:FuzzyThreshold` | `0.80` | D22 |
| `Files:MaxRegisteredFiles` | `50` | Guard against over-registration in Phase 2 |

Validation-on-start: `RoundingTolerance` must be > 0; `MaterialityThreshold` if present must be > 0; `CurrencyScale` must be 0–10; `FuzzyThreshold` must be 0.0–1.0.

---

## 5. Golden dataset extensions

`tests/fixtures/golden/` additions:

**`ledger.xlsx`** — generated from `ledger.csv` by the `make-golden-workbook` tool (Phase 2 extension). Used to validate `read_xlsx` queries return identical results to the CSV path.

**`accounting_formats/mixed_formats.csv`** — 30 rows, columns `reference` (string), `amount` (raw string). Representative values:
- `$1,234.56` (US with currency symbol)
- `(1,234.56)` (parentheses negative, US)
- `1.234,56` (EU format)
- `$  12.50` (extra whitespace)
- `(500)` (integer parentheses)
- `-250.00` (explicit negative)
- `1234` (no separator, no decimal)
- `$ 1,234.56 CR` (multi-symbol)
- `Total` (footer row — excluded)
- ` ` (whitespace-only — unparseable)
- Two genuinely ambiguous cases (e.g. `1,234` — unknown whether decimal or thousands)

`expected_parsed.csv` — exact expected normalized decimal for each row, or `NULL`.

**`fuzzy/invoice_names.csv`** — 20 vendor name variations (abbreviations: "Acme Corp." → "Acme Corporation"; typos: "Smithe Ltd" → "Smith Ltd"; suffixes: "TechVen" → "TechVentures Inc"). `ledger_names.csv` — ledger counterparts. `expected_matches.json` — 15 expected matches (confidence ≥ 0.80) + 5 expected non-matches, with expected confidence scores (± 0.02 tolerance in tests).

**`tieout/`:**
- `tieout_pass.json` — `{ ledger: 47250, bank: 47250, proposed_deltas: [], wp_total: 47250 }` → `arithmetic_ties_out: true, unexplained: 0`
- `tieout_reconciling.json` — `{ ledger: 47000, bank: 47500, proposed_deltas: [+500], wp_total: 47000 }` → ties out (47000 + 500 = 47500)
- `tieout_fail.json` — `{ ledger: 47000, bank: 47600, proposed_deltas: [+500], materiality: 50 }` → `unexplained: 100, above_materiality: true`

---

## 6. Test plan (write alongside the code)

| Suite | Cases (minimum) |
|---|---|
| **AccountingFormatNormalizer** (Core.Tests) | US `$1,234.56`; EU `1.234,56`; parentheses `(1,234.56)` → negative; bare `−1234.56`; currency-only `$` → failed; empty string → failed; whitespace-only → failed; footer `Total` → excluded; `(500)` integer; percent `12.5%` with AllowPercent; multi-symbol `$ 1,234.56 CR`; ambiguous `1,234` → failed with "ambiguous format"; `NormalizationReport` unparseable count matches; failed samples capped at 5; footer rows counted separately |
| **SqlGuard additions** (Core.Tests) | `read_xlsx` inside root → allowed; `read_xlsx` outside root → rejected; `read_parquet` inside root → allowed; `read_json` → rejected; `read_json_auto` → rejected; multi-source CTE JOIN (two `read_csv_auto`, both inside root) → allowed; JOIN with one path outside root → rejected; CTE without JOIN → allowed; all Phase 1 SqlGuard cases still green |
| **Golden math — multi-file** (Infra.Tests) | JOIN `ledger.csv` ↔ `bank.csv` via tool path → variances match `expected_variances.json` exactly; re-run ⇒ identical; `read_xlsx` on `ledger.xlsx` → same totals as CSV; normalization UDF active: `(1,234.56)` cell in ledger parses as `-1234.56` in aggregate |
| **FuzzyMatcher** (Core.Tests) | identical strings → 1.0; both empty → 1.0; one empty → 0.0; single-token exact → 1.0; single-token typo (`"smithe"` vs `"smith"`) → below 1.0, above 0.0; full `fuzzy/` fixture → 15 correct matches, 5 correct non-matches; determinism: same inputs called 100× → identical scores; threshold filter: below-threshold items have `IsAboveThreshold: false`; cap warning logged at 1001 items |
| **TieOutEngine** (Core.Tests) | `tieout_pass` → ties, no materiality flag; `tieout_reconciling` → ties with explained delta; `tieout_fail` → does not tie, above-materiality flag; below-materiality variant (threshold=200) → does not flag; `wp_total: null` → `wp_status: "unverified"`, arithmetic still runs; `wp_total` mismatch → `wp_status: "mismatch"`; materiality absent (`null`) → `materiality_status: "unconfigured"`, no flag |
| **SourceFileRegistry** (Infra.Tests) | register file inside root → row inserted with schema; re-register same path → upsert updates hash; list → `is_stale: false` when unchanged; list → `is_stale: true` after file modified; remove known id → row gone; register path outside root → `UnauthorizedAccessException`; migration idempotency (run twice → no error) |
| **API — files** (Backend.Tests) | `POST` outside root → 400 VALIDATION; `POST` inside root → 200 + `fileRegistered` event; `GET` returns `is_stale` correctly; `DELETE` known id → 204 + `fileRemoved`; `DELETE` unknown → 404; all `/api/files` routes require session token |
| **API — tieout** (Backend.Tests) | valid run_id → 200 with correct arithmetic; unknown run_id → 404; unknown file ids → 400; `wp_total` omitted → `wp_status: "unverified"`; tie-out call succeeds during an active run (lock-exemption verified) |
| **Bulk approve add-in** (jest, mocked Office.js) | sequential order: proposals approved in list order; stale on 3rd proposal → progress stops at 3, stale card highlighted, remaining not attempted; reject-all → no `approveWrite` calls, `/commit rejected` called for each; progress label updates: "Approving 1/5…" → "Approving 2/5…" |
| **SourceDocumentList** (jest) | renders registered files from `GET /api/files`; stale badge yellow when `is_stale: true`; remove click → `DELETE` call; add form → `POST /api/files` with path + kind; `fileRegistered` event adds row without re-fetch; `fileRemoved` event removes row |
| **TieOutCard** (jest) | `arithmetic_ties_out: true` → green ✓; `above_materiality: true` → red alert; `materiality_status: "unconfigured"` → neutral (no flag); `wp_status: "unverified"` → italic notice; `wp_status: "mismatch"` → yellow warning; "Run Tie-Out" with cell ref → `captureWpTotal` called; skip → `wp_total: null` in request |
| **Confidence badge** (jest) | `match_confidence: 0.87` → yellow "87% match" badge; `match_confidence: 0.95` → green "95% match"; no `match_confidence` → no badge |
| **E2E — multi-file** (manual, checklisted) | §0 demo on Windows desktop Excel; results in `specs/PHASE_2_E2E_RESULTS.md` |
| **E2E — Mac** (manual) | same checklist on Mac desktop Excel |

CI: `dotnet test` + `npm test` green required; golden-math drift on multi-file JOIN fails the build. All Phase 1 test suites must remain green — any regression blocks Phase 2 merge.

---

## 7. Task list

> **Conventions:** ID `T-2xx`; **Size** S ≈ ≤1 day, M ≈ 2–4 days; **Deps** = must be complete.
> Phase 1 IDs referenced as `P1:T-1xx`. Acceptance = the task is done when that statement is
> demonstrably true. Order within a workstream is execution order. Workstreams B/C/D run in
> parallel after A is complete.

### Workstream A — Scaffolding & fixture extensions

- [ ] **T-201 · S · deps: P1:T-164** Extend golden fixtures per §5: `accounting_formats/mixed_formats.csv` + `expected_parsed.csv`; `fuzzy/invoice_names.csv` + `ledger_names.csv` + `expected_matches.json`; `tieout/*.json`; update `make-golden-workbook` tool to also write `ledger.xlsx`.
  *Acceptance:* all files committed; `make-golden-workbook` regenerates `ledger.xlsx` from `ledger.csv` and both open correctly.

- [ ] **T-202 · S · deps: P1:T-164** Versioned migration runner + Phase 2 DDL: `schema_migrations` table; `source_files` table migration per §4.1; applied on backend startup after chain verification; idempotent.
  *Acceptance:* startup creates both tables if absent; running the migration a second time is a no-op without error.

- [ ] **T-203 · S · deps: P1:T-104** Config additions per §4.11: typed options classes (`ReconciliationOptions`, `MatchingOptions`, `FilesOptions`); validation-on-start (negative materiality/tolerance/threshold → fatal, clear message); nullable materiality is valid.
  *Acceptance:* missing `RoundingTolerance` falls back to 0.01 without crash; `MaterialityThreshold: -1` → fatal on startup with named key; `FuzzyThreshold: 1.5` → fatal.

### Workstream B — Math & matching engine

- [ ] **T-211 · M · deps: T-201** `AccountingFormatNormalizer` + `NormalizationOptions` + `NormalizationReport` per §4.2: all normalization rules, auto-detect decimal mark, footer-row heuristic, failed-samples cap.
  *Acceptance:* normalization suite (§6) green; `mixed_formats.csv` processed → output exactly matches `expected_parsed.csv` row-for-row.

- [ ] **T-212 · M · deps: P1:T-111, T-201** `SqlGuard` extensions per §4.3: `read_xlsx`/`read_parquet` allow-listed; `read_json`/`read_json_auto` explicitly rejected; multi-source JOIN + CTE path-extraction; all Phase 1 guard tests still green.
  *Acceptance:* SqlGuard additions suite (§6) green; Phase 1 SqlGuard suite green with no changes.

- [ ] **T-213 · M · deps: T-212, T-221** `SchemaInspector.Describe` per §4.4; registered-file summary builder; normalization UDF registration on `DuckDbConnectionFactory`; `read_xlsx` integration test (ledger.xlsx → same totals as CSV).
  *Acceptance:* golden multi-file suite (§6) green through the tool path; a JOIN across `ledger.csv` and `bank.csv` via registered canonical paths returns correct variances; normalization UDF active (`(1,234.56)` parses as -1234.56 in an aggregate).

- [ ] **T-214 · M · deps: T-201** `FuzzyMatcher` + `TokenNormalizer` + `FuzzyMatchResult` + `FindFuzzyMatchesTool` per §4.5: Jaccard algorithm, threshold, 1000-item cap with warning, tool registration in `AgentRunner`.
  *Acceptance:* FuzzyMatcher suite (§6) green, including full fuzzy fixture (15 matches + 5 non-matches within ± 0.02 tolerance); determinism test; cap warning fires at 1001 items.

### Workstream C — Registry & tie-out

- [ ] **T-221 · M · deps: T-202, P1:T-141** `SourceFileRegistry` + `FileHasher` per §4.1: CRUD, path canonicalization (using SqlGuard's existing path utility), hash computation, staleness flag; `FilesController` per §4.8; SignalR `fileRegistered`/`fileRemoved`.
  *Acceptance:* registry API suite (§6) green; registering a path outside engagement root → 400; `fileRegistered` SignalR event fires and includes the full file record.

- [ ] **T-222 · M · deps: T-221, T-213** `TieOutEngine` + `TieOutConfig` + `TieOutResult` + `ApprovedProposalSummary` reader (from audit log by `run_id`) per §4.7; `ReconciliationController` `POST /api/reconciliation/tieout` per §4.8; run-lock exempt; `run_tie_out` audit log entry appended; SignalR `tieoutCompleted`.
  *Acceptance:* TieOutEngine suite (§6) green; tie-out API test green; call during active run succeeds (lock-exemption confirmed); audit log contains `run_tie_out` entry after each call.

- [ ] **T-223 · S · deps: T-222** `captureWpTotal` in `office/excel.ts` per §4.9; `TieOutCard` component wired to `tieoutCompleted` SignalR event; "Run Tie-Out" modal + flow per §4.9.
  *Acceptance:* TieOutCard jest tests (§6) green — all four `wp_status` variants render correctly; `captureWpTotal` unit test (mocked Office.js) returns string value or null; skip path sends `wp_total: null`.

### Workstream D — Batch UI & add-in

- [ ] **T-231 · M · deps: P1:T-155** `ProposalList` updated for N proposals: virtual-scroll for lists > 10 cards; `DiffCard` confidence badge per §4.9; `jumpTo` extension (row number) in `office/excel.ts`.
  *Acceptance:* 50-card list renders in < 200 ms (jest snapshot); confidence badge jest tests (§6) green; jump-to-row scrolls to correct row in Excel (manual check).

- [ ] **T-232 · M · deps: T-231** Bulk approve + bulk reject per §4.9: [Approve All] / [Reject All] buttons; sequential loop; stale-stop; progress label; no parallel calls; reject-all no-write path.
  *Acceptance:* bulk-approve jest suite (§6) green; manual: bulk-approving 5 proposals writes all 5 cells sequentially and produces 5 audit-log rows in order; stale on card 3 stops at 3 and surfaces the stale card.

- [ ] **T-233 · S · deps: T-223, T-232** `SourceDocumentList` panel per §4.9: file list with stale dot, add-file inline form (path text input + kind select), remove action; wired into task pane layout.
  *Acceptance:* SourceDocumentList jest tests (§6) green; manual: add a file → appears in list within 1 second via SignalR (no re-fetch); remove → disappears.

### Workstream E — System prompt, integration, demo

- [ ] **T-241 · M · deps: T-213, T-214** Phase 2 system prompt `agent-system-v2.md` per §4.10: registered-files block, multi-file SQL instructions, fuzzy tool instructions, tie-out note; `AgentRunner` selects v2 prompt when Phase 2 tools are registered; content hash in audit log entries.
  *Acceptance:* live smoke (real Anthropic key + two registered files): agent writes JOIN SQL using the registered canonical paths (not a hardcoded path); agent calls `find_fuzzy_matches` when given invoice names that don't exactly match ledger names; prompt hash changes when the file changes (determinism check).

- [ ] **T-242 · M · deps: T-213, T-232, T-241** Multi-file E2E (mocked LLM at gateway seam, real DuckDB + registry + audit log + real Excel via `demo.xlsx`): §0 demo path — register ledger + bank → prompt → N diff cards render with at least one fuzzy-confidence badge → bulk approve → all cells write + tint → N audit-log rows, chain verifies; identical re-run.
  *Acceptance:* E2E checklist passes on Windows desktop Excel; results recorded in `specs/PHASE_2_E2E_RESULTS.md`; re-run determinism asserted.

- [ ] **T-243 · M · deps: T-222, T-223, T-232** Tie-out integration: after bulk approve in E2E fixture, run tie-out with a WP total cell → `tieoutCompleted` fires → card shows green ✓; with planted imbalance fixture (`tieout_fail.json`) → red above-materiality flag; WP cell closed (null) → "unverified" card, no failure.
  *Acceptance:* tie-out integration test (§6) green; manual in Excel: tie-out card appears and updates correctly after bulk approve; planted-imbalance scenario shows the red flag.

- [ ] **T-244 · S · deps: T-242, T-243** Same E2E on Mac desktop Excel (same checklist as T-242/T-243).
  *Acceptance:* E2E checklist passes on Mac; any deviations from Windows filed as issues with `phase-2` + `mac` labels.

- [ ] **T-245 · S · deps: T-244** Phase 2 close-out: README section for "registering files, running reconciliation, triggering tie-out"; ADR notes for in-task decisions (SQL parser multi-source extension, normalization UDF approach, fuzzy algorithm choice); update `TECHNICAL_DESIGN.md` §13 Phase 2 checkboxes; list contract changes Phase 3 (OpenXML) needs from the registry/audit-log.
  *Acceptance:* a new developer can reproduce the §0 demo from the README alone; `PHASE_2_E2E_RESULTS.md` committed; all Phase 2 task checkboxes ticked in `TECHNICAL_DESIGN.md`.

### Dependency graph (summary)

```
A: T-201, T-202, T-203   (independent — run in parallel)

B: T-211(T-201)
   T-212(P1:T-111, T-201)
   T-213(T-212, T-221)      ← needs registry before building file-summary block
   T-214(T-201)

C: T-221(T-202, P1:T-141)
   T-222(T-221, T-213)
   T-223(T-222)

D: T-231(P1:T-155)
   T-232(T-231)
   T-233(T-223, T-232)

E: T-241(T-213, T-214)
   T-242(T-213, T-232, T-241)
   T-243(T-222, T-223, T-232)
   T-244(T-242, T-243)
   T-245(T-244)
```

Critical path: **T-202 → T-221 → T-213 → T-222 → T-243 → T-244 → T-245**
Parallel fast path: **T-214 → T-241 → T-242** (can race against the registry/tie-out path)

---

## 8. Definition of done (Phase 2 gate)

1. §0 demo passes live on Windows **and** Mac desktop Excel (T-242/T-244/T-243).
2. All automated suites in §6 are green in CI with the LLM mocked; multi-file golden-math drift fails the build.
3. All Phase 1 test suites are still green — no regression (asserted in CI as a required check).
4. Multi-file JOIN via the tool path produces identical results across re-runs (determinism check in E2E).
5. Fuzzy-match proposals display confidence badges; no proposal below the configured threshold reaches the UI (asserted by mocked-LLM agent-loop test).
6. Bulk approve writes all N cells sequentially; stale detection mid-batch stops without writing the stale value; audit log contains exactly the approved entries, no more.
7. Tie-out passes the clean fixture and flags the planted imbalance above materiality (T-243).
8. WP total unavailable (null) → `wp_status: "unverified"` — does not block the arithmetic result display.
9. Registering a path outside the engagement root → 400; SqlGuard blocks cross-root paths in JOIN queries (regression-tested).
10. Tie-out and `/commit` are exempt from the run-lock; all new `/api/files` and `/api/reconciliation/tieout` routes require the session token.
11. Accounting-format normalization processes `mixed_formats.csv` to `expected_parsed.csv` exactly, including footer exclusion and ambiguous-format reporting.
12. Close-out (T-245) merged: README, ADRs, design-doc checkboxes, Phase 3 contract notes.

---

## 9. Risks specific to Phase 2 execution

| Risk | Watch-for / fallback |
|---|---|
| `read_xlsx` via DuckDB slow on large files (multi-sheet, many rows) | Benchmark in T-213 against a 10k-row fixture; fallback: convert XLSX → CSV at registration time (a backend ingestion step), query the CSV instead |
| DuckDB normalization UDF overhead at full-column scan scale | Profile in T-213 on 200k-row fixture; fallback: run normalization as a pre-registration pass that writes a normalized CSV sidecar, query that |
| Fuzzy matching on large arrays (>1k vendor names) is O(n²) | Cap at 1,000 items per call (warn, don't fail); for larger sets the agent is instructed to pre-filter by exact prefix before calling fuzzy |
| Tie-out "explained" (D28) incorrect for proposals touching non-monetary cells | Proposal validation can assert `decimal.TryParse` succeeds on both `old_value` and `new_value` for any proposal in a reconciliation run; agent instructed to emit monetary proposals only |
| Excel closed between bulk approve and tie-out (WP-total leg unavailable) | D25 handles this gracefully; the arithmetic on ledger + bank still runs; "unverified" notice is shown |
| SqlGuard multi-function path extraction more complex than expected | T-212 is isolated; fallback: require the model to use CTEs with single-argument `read_csv_auto` / `read_xlsx` calls (simpler extraction surface) rather than inline multi-argument variants |
| Locale decimal-mark auto-detection produces false positives (`1,234` — separator or decimal?) | Surface as "ambiguous format" in `NormalizationReport`; never silently pick; auditor sees the unparseable count and can investigate |
| Phase 1 tests break due to SqlGuard or SelectionLoader changes | T-212 acceptance explicitly requires P1 test suite green; run the full suite as a gate before T-212 is merged |
