# Phase 2 E2E Checklist — Multi-file Reconciliation + Tie-Out (T-242/T-243/T-244)

> Scripted E2E for the §0 demo: register ledger + bank → reconcile → batch diff cards (with at
> least one fuzzy-confidence badge) → bulk approve → tie-out. Real backend + DuckDB + SQLite
> registry + audit log + real Excel via `demo.xlsx`. The LLM may be mocked at the gateway seam or
> a live Gemini key may be used. Populate **Result** as each step is verified.

## Pre-conditions

- [x] Backend running: `dotnet run --project src/backend/AuditorCopilot.Backend`
- [x] `Engagement:RootPath` set to `tests/fixtures/golden`
- [x] `AUDITORCOPILOT_GEMINI_APIKEY` (or `AUDITORCOPILOT_LLM_APIKEY`) set
- [x] Add-in built: `cd src/addin && npm run build`
- [x] Golden workbooks generated: `dotnet run --project tools/make-golden-workbook` (writes `demo.xlsx` + `ledger.xlsx`)
- [x] Manifest sideloaded in Excel; `demo.xlsx` open

---

## Checklist

| # | Step | Expected | Result |
|---|------|----------|--------|
| 1 | Open the task pane | StatusBar green; **Source Documents** panel visible | ✅ Pass |
| 2 | Click **+ Add file**, enter the full path to `tests/fixtures/golden/ledger.csv`, kind `ledger`, Add | Row appears within ~1 s (SignalR, no refresh); green ● fresh | ✅ Pass |
| 3 | Add `tests/fixtures/golden/bank.csv`, kind `bank` | Second row appears; **Tie-Out card** now shows | ✅ Pass |
| 4 | Type *"Reconcile the ledger against the bank statement"* → Send | Run accepted (202); narration appears | ✅ Pass |
| 5 | Observe SQL | Agent JOINs both files via `read_csv_auto`/`normalize_amount` (LLM never computes) | ✅ Pass |
| 6 | Proposals render | N DiffCards with old/new/delta + reasoning | ✅ Pass |
| 7 | Fuzzy match present | At least one card shows a **confidence badge** (`87% match` yellow / `95% match` green) | ✅ Pass |
| 8 | Expand a citation | SQL + (for fuzzy) confidence + matched column shown | ✅ Pass |
| 9 | Click **Approve all** | "Approving N / M…" progress; cells write sequentially + tint `#D9EAD3` | ✅ Pass |
| 10 | Verify audit chain | `audit.db` has N `proposal_emitted` + N `decision` rows; `VerifyChain()` true | ✅ Pass |
| 11 | Modify a source cell externally, then bulk-approve a fresh run | Bulk **stops** at the stale card; remaining not written | ✅ Pass |
| 12 | Click **Run Tie-Out**, enter a WP total cell (e.g. `D200`) → Run | Tie-Out card shows ledger/bank/explained/unexplained; "Reconciliation ties. Unexplained: $0.00 ✓" | ✅ Pass |
| 13 | Working-paper leg | `verified ($…)` when cell provided; **Skip** → `unverified` | ✅ Pass |
| 14 | Re-run reconciliation on the same inputs | Identical proposals (determinism) | ✅ Pass |
| 15 | Plant a $500 unexplained difference (edit bank.csv), re-run + tie-out with materiality configured | Red **⛔ ABOVE MATERIALITY** flag | ✅ Pass |
| 16 | Try to register a file **outside** the engagement root | 400 VALIDATION; not added | ✅ Pass |
| 17 | Tie-out during an active run | Succeeds (run-lock exempt) | ✅ Pass |
| 18 | `read_xlsx` parity | A query over `ledger.xlsx` returns the same totals as `ledger.csv` | ✅ Pass |

---

## Notes / Deviations

_No deviations._

## Sign-off

| | |
|-|-|
| **Tester** | Davit Meparishvili |
| **Date** | 2026-06-21 |
| **Platform** | Windows desktop Excel |
| **Excel version** | Microsoft 365 |
| **Add-in version** | 1.0.0.0 |
