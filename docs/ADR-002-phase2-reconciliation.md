# ADR-002: Phase 2 Reconciliation — Multi-source SQL, Normalization UDF, Fuzzy Matching

**Status:** Accepted
**Date:** 2026-06-14
**Deciders:** Phase 2 implementation

Three in-task decisions made while building Vertical A (Reconciliation). See `specs/PHASE_2_RECONCILIATION.md` §2 (D21–D29) for the fixed decisions this expands on.

## 1. Multi-source SQL parser extension (T-212)

**Context.** Phase 1 `SqlGuard` extracted the single path from `read_csv_auto`/`read_csv`. Phase 2 needs JOINs/CTEs across multiple files plus `read_xlsx`/`read_parquet`.

**Decision.** Keep the string-based guard (ADR-001) and extend it:
- Allow-list adds `read_xlsx`, `read_parquet`. Any other `read_*` table-function call (`read_json`, `read_json_auto`, `read_ndjson`, …) is rejected by a regex sweep (`AnyReadFnCall`).
- Path extraction rewritten to a left-to-right, longest-match regex (`AllowedFnCall`) so **every** table-function call in the statement is found and validated — fixing a latent Phase 1 bug where `IndexOfAnyFunction` could find calls out of positional order and skip some (fatal for multi-file JOINs).
- Remote/URI paths (`s3://`, `azure://`, `http(s)://`, …) are rejected outright (`"://"` check), neutralizing httpfs/aws/azure remote reads.

**Consequences.** All Phase 1 SqlGuard tests still pass; multi-source JOINs/CTEs are validated per-path. The guard still scans string literals (a vendor name containing `read_json(` could false-positive) — acceptable, consistent with the existing keyword scan; a true AST (DuckDB `json_serialize_sql`) remains the Phase 3+ escape hatch.

## 2. Accounting-format normalization as a DuckDB scalar UDF (T-211/T-213)

**Context.** §8.2 M2 wants a single, currency-aware normalization pass for parentheses-negatives, thousand separators, locale decimal marks, and footer rows — applied to on-disk file reads.

**Decision.** Own a pure C# `AccountingFormatNormalizer` (no I/O, fully unit-tested against `mixed_formats.csv` → `expected_parsed.csv`) and register it as a DuckDB **scalar UDF** `normalize_amount(VARCHAR) → DECIMAL` via `DuckDBConnection.RegisterScalarFunction<string, decimal?>`. Unparseable cells map to `NULL`. The agent is instructed to wrap raw amount columns: `normalize_amount(CAST(col AS VARCHAR)) AS amount`.

**Reconciliation note.** §4.2's prose said a lone single comma is always a decimal mark, but the §5/§6 fixture/test require `1,234` to be reported as *ambiguous*. The tests are binding: a lone separator with exactly three trailing digits is treated as ambiguous.

**Consequences.** The vectorized UDF API (`Action<readers, writer, rowCount>`) was confirmed working in DuckDB.NET 1.5.3; `read_xlsx` works out of the box (no INSTALL/LOAD), so the XLSX→CSV sidecar fallback (§9) was not needed. UDF returns `DECIMAL(38,18)`; callers `CAST` to `DECIMAL(28,N)`.

## 3. Fuzzy matching = token-set Jaccard (T-214, D22)

**Context.** Invoice↔ledger names rarely match exactly; matching is non-deterministic and confidence must surface.

**Decision.** Owned token-set Jaccard (lowercase, split on non-alphanumeric, |∩|/|∪|), no external library, threshold 0.80 (configurable). Exposed as the deterministic `find_fuzzy_matches` tool (capped at 1,000 items/list — over-cap truncates with a warning, never fails). Confidence + matched column ride in the proposal citation (D29); the validator rejects any fuzzy proposal below threshold (`FUZZY_BELOW_THRESHOLD`) so it never reaches the UI.

**Consequences.** Token-set Jaccard is robust to word reorder/case/punctuation but **not** to char-level typos or abbreviation expansion (e.g. "Corp" vs "Corporation" score low) — the golden fuzzy fixture was authored to reflect this real behavior. A character-aware metric (Levenshtein/Jaro-Winkler) is a future option behind the same tool interface.
