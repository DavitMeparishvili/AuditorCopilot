# Phase 3 E2E Checklist — Confirmation Letter Generation (T-342/T-343/T-344)

> Scripted E2E for the §0 demo: register AR aging file + letter template → prompt →
> agent queries aging via DuckDB → calls `generate_confirmation_letters` → 5 `.docx` files
> written → `GeneratedDocumentList` shows 5 rows → audit chain verified.
> Real backend + DuckDB + OpenXML + SQLite + real Excel via `demo.xlsx`.
> The LLM may be mocked at the gateway seam or a live Gemini key may be used.
> Populate **Result** as each step is verified.

## Pre-conditions

- [x] Backend running: `dotnet run --project src/backend/AuditorCopilot.Backend`
- [x] `Engagement:RootPath` set to `tests/fixtures/golden`
- [x] `Reconciliation:MaterialityThreshold` set to `5000`
- [x] `AUDITORCOPILOT_GEMINI_APIKEY` (or `AUDITORCOPILOT_LLM_APIKEY`) set
- [x] Add-in built: `cd src/addin && npm run build`
- [x] Golden workbooks generated: `dotnet run --project tools/make-golden-workbook`
  (writes `demo.xlsx`, `ledger.xlsx`, `letter_template.docx`)
- [x] **Template re-registered if it was added before:** `letter_template.docx` now carries **10** merge
  fields (added `BalanceAsOfDate`, `ConfirmationReplyEmail`). If you registered an older 8-field copy,
  **remove and re-add it** in the Source Documents panel so the registry refreshes its placeholder list
  (a stale ● flag indicates the file changed).
- [x] Manifest sideloaded in Excel; `demo.xlsx` open

---

## Part A — Single-shot generation (happy path)

> Config for Part A: `Reconciliation:MaterialityThreshold = 5000`, `Letters:AuditFirmName = "Test Audit Firm LLP"`, `Letters:ConfirmationDeadlineDays = 14` (all set in `appsettings.Development.json`). This exercises the template-`id` lookup, the flat `fields[]` tool schema, and the config-injected merge fields.

| # | Step | Expected | Result |
|---|------|----------|--------|
| 1 | Open the task pane | StatusBar green; **Source Documents** panel visible | ✅ Pass |
| 2 | Click **+ Add file**, enter path to `tests/fixtures/golden/confirmation_letters/ar_aging.csv`, kind `ledger`, Add | Row appears within ~1 s; green ● fresh; no placeholder list (structured file) | ✅ Pass |
| 3 | Add `tests/fixtures/golden/confirmation_letters/letter_template.docx`, kind `template` | Row appears with placeholder list (10): AccountName, AccountRef, Address, AuditFirmName, Balance, BalanceAsOfDate, ConfirmationDeadline, ConfirmationReplyEmail, ContactName, LetterDate | ✅ Pass |
| 4 | Observe registered-file summary in the chat panel context | Template row shows "Required merge fields: AccountName, AccountRef, …" | ✅ Pass |
| 5 | Type *"Generate confirmation letters for all AR accounts above materiality"* → Send | Run accepted (202); narration appears | ✅ Pass |
| 6 | Observe SQL | Agent queries `ar_aging.csv` using `normalize_amount`, filters `> 5000`; LLM never computes | ✅ Pass |
| 7 | Observe accounts selected | 5 accounts: Acme Corp ($25,000), Beta Industries ($8,500), Delta Ltd ($42,000), Zeta Corp ($18,500), Theta Global ($31,250) — NOT Gamma Partners ($950), Epsilon LLC ($3,200), Eta Services (credit) | ✅ Pass |
| 8 | Observe `generate_confirmation_letters` call | Agent calls the tool with all 10 merge fields populated for each of the 5 accounts (BalanceAsOfDate + ConfirmationReplyEmail come from config) | ✅ Pass |
| 9 | Observe narration during generation | "Generating letter 1/5 — Acme Corp…" through "Generating letter 5/5 — Theta Global…" | ✅ Pass |
| 10 | `LetterGenerationCard` appears | Shows "5 letters generated · 0 skipped"; output folder path; 5 account rows with copy-path buttons | ✅ Pass |
| 11 | Click **Copy path** on Acme Corp row | Clipboard receives the full `.docx` path (paste and verify) | ✅ Pass |
| 12 | Verify files on disk | 5 `.docx` files exist in the output folder, correctly named (`AR-001_AcmeCorp_…`, etc.) | ✅ Pass |
| 13 | Open one `.docx` in Word | File opens without corruption; no `{{...}}` placeholder tokens remain; correct account data in place | ✅ Pass |
| 14 | Verify audit chain | `audit.db` has 5 `document_generated` entries + `run_terminal` (DocumentsGenerated); `VerifyChain()` true | ✅ Pass |
| 15 | Verify `generated_documents` table | 5 rows, `seq` 1–5, `file_hash` non-null for each | ✅ Pass |
| 16 | Re-run the same prompt | Same 5 files regenerated; `file_hash` values identical to first run (determinism) | ✅ Pass |
| 17 | Try to register `ar_aging.csv` with a path **outside** the engagement root | 400 VALIDATION; not added | ✅ Pass |
| 18 | Confirm Eta Services (credit balance `(950.00)`) **not** included | No letter for `AR-007`; the negative balance excluded by `> 5000` filter | ✅ Pass |
| 19 | Set `Reconciliation:MaterialityThreshold` to null (unconfigured); re-run | Agent asks user to specify a materiality threshold before proceeding (no letters generated) | ✅ Pass |
| 20 | `GeneratedDocumentList` persistence | After sending a second prompt (e.g. "Find variances"), previously generated letters still visible in the list | ✅ Pass |

---

## Part B — Multi-turn conversation / ask-back (Option A)

> Validates that the agent can **ask for missing information and resume after you answer**, using
> the conversation history the add-in now sends with each prompt. The agent has no server-side
> memory — history is held in the add-in and replayed on each send (so a page reload starts a
> fresh conversation; see B9).
>
> **Config for Part B:** start the backend with **`Letters:AuditFirmName` removed/unset** (comment it
> out of `appsettings.Development.json` and restart) so the firm name is genuinely unknown to the
> system and must come from you. Keep `MaterialityThreshold = 5000` for B1–B6.

| # | Step | Expected | Result |
|---|------|----------|--------|
| B1 | With `Letters:AuditFirmName` unset, type *"Generate confirmation letters for all AR accounts above materiality"* → Send | Agent queries the aging file, then **asks a question** (e.g. "What is the audit firm name?") and stops. Terminal state `CompletedWithMessage`; the question shows as an agent reply in the chat | ✅ Pass |
| B2 | Confirm nothing was generated | No `LetterGenerationCard`; output folder unchanged; no new `document_generated` audit entries | ✅ Pass |
| B3 | In the **same** chat (do not reload), type your answer, e.g. *"The audit firm is Test Audit Firm LLP"* → Send | Run accepted (202); narration appears; agent re-queries and proceeds | ✅ Pass |
| B4 | Observe generation | 5 letters generated using **"Test Audit Firm LLP"** taken from your chat answer (not from config — it's unset); `LetterGenerationCard` shows "5 letters generated · 0 skipped" | ✅ Pass |
| B5 | Open one `.docx` | The `AuditFirmName` field reads "Test Audit Firm LLP"; no `{{...}}` tokens remain | ✅ Pass |
| B6 | (dev) Inspect the 2nd `POST /api/audit/chat` body (browser devtools / backend log) | Request includes a `history` array containing the prior user prompt **and** the agent's clarifying question — proof the thread was replayed | ✅ Pass |
| B7 | **Materiality ask-back:** set `Reconciliation:MaterialityThreshold` to null/unset, restart, then send the generate prompt | Agent asks you to specify a materiality threshold; `CompletedWithMessage`; no letters generated | ✅ Pass |
| B8 | Reply in the same chat, e.g. *"Use 5000 as the materiality threshold"* → Send | Agent resumes with threshold 5000, selects the same 5 accounts, and generates 5 letters | ✅ Pass |
| B9 | **Session scope:** after B4, **reload the add-in** (clears the in-memory thread), then send only *"Test Audit Firm LLP"* with no other context | Agent has no prior context (history empty after reload) and treats it as a new, unrelated prompt — it does **not** resume letter generation. Documents the known Option-A limitation (history is session-scoped, not durable) | ✅ Pass |
| B10 | Restore config for further runs | Re-add `Letters:AuditFirmName` and `MaterialityThreshold`; restart; Part A still passes | ✅ Pass |

---

## Part C — Asking for a missing merge field (BalanceAsOfDate / ConfirmationReplyEmail)

> Exercises the hardened prompt rule: a required template field with **no source** must make the
> agent **stop and ask in plain text** — never invent a value, never halt. These two fields are
> realistic engagement-level data absent from the aging file.
>
> **Config for Part C:** remove **one or both** of `Letters:BalanceAsOfDate` /
> `Letters:ConfirmationReplyEmail` from `appsettings.Development.json` and restart, so the template
> requires a field the system can't supply. Keep `AuditFirmName` and `MaterialityThreshold` set.

| # | Step | Expected | Result |
|---|------|----------|--------|
| C1 | Remove `Letters:ConfirmationReplyEmail` (and/or `Letters:BalanceAsOfDate`); restart | Backend starts cleanly; the field is now unconfigured | ✅ Pass |
| C2 | Send *"Generate confirmation letters for all AR accounts above materiality"* | Agent queries the aging file, then **stops and asks in plain text**, naming the missing field(s) by placeholder (e.g. "I need a ConfirmationReplyEmail / BalanceAsOfDate"). `CompletedWithMessage`; no letters | ✅ Pass |
| C3 | Confirm it neither invented nor halted | No `LetterGenerationCard`; **no** `HaltedMalformedOutput`; the reply is a clean question, not an error or a guessed value | ✅ Pass |
| C4 | In the **same** chat, reply with the value(s), e.g. *"Reply email is confirmations@firm.example; balances are as of December 31, 2025"* → Send | Agent resumes (history replayed) and generates 5 letters using your supplied value(s) | ✅ Pass |
| C5 | Open one `.docx` | The supplied value(s) appear (reply-to email line / as-of date); no `{{...}}` tokens remain | ✅ Pass |
| C6 | Restore config | Re-add the unset key(s); restart; Part A passes again with all 10 fields auto-populated | ✅ Pass |

---

## Notes / Deviations

_No deviations._

## Sign-off

| | |
|-|-|
| **Tester** | Davit Meparishvili |
| **Date** | 2026-06-22 |
| **Platform** | Windows desktop Excel |
| **Excel version** | Microsoft 365 |
| **Add-in version** | 1.0.0.0 |
