# Phase 1 E2E Checklist — Mocked-LLM Run (T-161)

> Scripted E2E using a mocked LLM at the gateway seam, real backend + DuckDB + SQLite audit log +
> real Excel via the demo workbook.  Populate the **Result** column as each step is verified.

## Pre-conditions

- [ ] Backend is running: `dotnet run --project src/backend/AuditorCopilot.Backend`
- [ ] `Engagement:RootPath` set to `tests/fixtures/golden` (via user-secrets or env var)
- [ ] `AUDITORCOPILOT_LLM_APIKEY` set (may be a dummy value for mocked runs)
- [ ] Add-in built: `cd src/addin && npm run build`
- [ ] `demo.xlsx` generated: `cd tools/make-golden-workbook && dotnet run`
- [ ] Manifest sideloaded in Excel (Insert → Add-ins → Upload My Add-in → `src/addin/manifest.xml`)

---

## Checklist

| # | Step | Expected | Result |
|---|------|----------|--------|
| 1 | Open `tests/fixtures/golden/demo.xlsx` in desktop Excel | Workbook opens; task pane visible | |
| 2 | Open the AuditorCopilot task pane | StatusBar shows green Backend dot | |
| 3 | Select the ledger range `A1:D201` on the `Recon` sheet | Range highlighted | |
| 4 | Type "Find the variances" in the prompt box | Input accepts text | |
| 5 | Click **Send** | Run accepted (202); `runStarted` event fires | |
| 6 | Observe status updates | Narration messages appear in the chat panel | |
| 7 | Proposals appear (or informational reply) | DiffCard(s) rendered with old/new values, delta, reasoning | |
| 8 | Expand citations on a card | SQL + source file shown | |
| 9 | Click **Jump to cell** on a proposal | Excel scrolls to + selects the target cell | |
| 10 | Click **Approve** on one proposal | Cell updates to new value; tint `#D9EAD3` applied | |
| 11 | Card status changes to "approved" | Badge shows "approved" | |
| 12 | Open `%LOCALAPPDATA%/AuditorCopilot/audit.db` and verify chain | `VerifyChain()` returns true; decision row present | |
| 13 | Re-run the same query on the same selection | Identical proposals returned (determinism) | |
| 14 | While a run is active, send a second chat request | 409 AGENT_BUSY; busy state visible in add-in | |
| 15 | Click **Cancel** during an active run | Run stops; `Cancelled` terminal state logged | |
| 16 | Disconnect the network or black-hole the LLM endpoint | `LLM_UNREACHABLE` error banner appears; backend stays healthy | |
| 17 | Click **Reject** on a proposal | Card shows "rejected"; log row present | |
| 18 | Approve a proposal after its cell was modified externally | Card shows "Stale"; no cell write; stale decision logged | |
| 19 | Check `/healthz` response | `{ status: "ok", llm: "online", auditChain: "verified" }` | |
| 20 | Bulk approve all remaining pending proposals | All cells updated; all decisions logged | |

---

## Notes / Deviations

_Record any deviations, workarounds, or known gaps found during the run._

---

## Sign-off

| | |
|-|-|
| **Tester** | |
| **Date** | |
| **Platform** | Windows desktop Excel / Mac desktop Excel |
| **Excel version** | |
| **Add-in version** | 1.0.0.0 |
