# ADR-001: SqlGuard Parsing Approach

**Status:** Accepted  
**Date:** 2026-06-13  
**Deciders:** Phase 1 implementation

## Context

SqlGuard needs to parse and validate SQL before letting DuckDB execute it.  Two approaches were considered:

1. **Use DuckDB's own parser** (via `SELECT json_serialize_sql(?)`) — authoritative but complex to integrate without execution.
2. **Custom string-based rule set** — simpler; covers the Phase 1 allow-list exactly; catches the attack surface without a heavy dependency.

## Decision

Custom string-based rule set implemented in `SqlGuard.cs`:

- Normalises whitespace and case for keyword detection.
- Rejects any statement not starting with `SELECT` (after stripping leading whitespace/comments).
- Rejects semicolons (multi-statement prevention).
- Rejects banned keywords: `INSERT`, `UPDATE`, `DELETE`, `DROP`, `CREATE`, `ALTER`, `ATTACH`, `INSTALL`, `LOAD`, `COPY`, `EXPORT`, `PRAGMA`, `SET`.
- Extracts file paths from `read_csv_auto`/`read_csv` calls and validates them against the engagement root.
- Appends or lowers `LIMIT` to the configured row cap.

## Consequences

- **More restrictive than DuckDB's grammar** — acceptable for Phase 1; false positives (rejected valid SQL) are preferable to false negatives (allowed malicious SQL).
- Phase 2 will add `read_xlsx` and Parquet; the allow-list just extends.
- If a true SQL AST is needed for Phase 3+ complexity, DuckDB's `json_serialize_sql` can replace this, keeping the same guard interface.

## Note on atomicity of re-read/write in `approveWrite`

`Excel.run` batches operations and sends them in one round-trip. The re-read and conditional write are inside the same `Excel.run` callback, so the window for a race is milliseconds (within one JS microtask). This is accepted for Phase 1; a fully atomic compare-and-swap inside `Excel.run` is not available in the Office.js API.
