# Phase 3.5 E2E Checklist — Auditor-Configurable Template Bindings (T-351–T-359)

> Scripted E2E for the §0 demo: configure per-field bindings in the Template Parameters panel →
> type one prompt → resolver fills all bound fields deterministically → `ask` field triggers one
> agent question → auditor answers → 5 byte-deterministic `.docx` files generated with no
> `appsettings` changes and no column hand-mapping by the LLM.
> Real backend + DuckDB + OpenXML + SQLite + real Excel via `demo.xlsx`.
> Populate **Result** as each step is verified.

## Pre-conditions

- [x] Backend running: `dotnet run --project src/backend/AuditorCopilot.Backend`
- [x] `Engagement:RootPath` set to `tests/fixtures/golden`
- [x] `Reconciliation:MaterialityThreshold` set to `5000`
- [x] `AUDITORCOPILOT_GEMINI_APIKEY` (or `AUDITORCOPILOT_LLM_APIKEY`) set
- [x] `Letters:AuditFirmName` and `Letters:ConfirmationReplyEmail` **removed/unset** from
      `appsettings.Development.json` — they must come from bindings, not config
- [x] `Letters:ConfirmationDeadlineDays` may be left at any value; the binding overrides it
- [x] Add-in built: `cd src/addin && npm run build`
- [x] Manifest sideloaded in Excel; `demo.xlsx` open
- [x] Golden files present: `tests/fixtures/golden/confirmation_letters/ar_aging.csv`
      and `tests/fixtures/golden/confirmation_letters/letter_template.docx`

---

## Part D — Configure bindings in the panel then generate (happy path)

> Validates the full §0 demo: panel → bind all 10 fields → prompt → resolver fills every bound
> field → agent asks only for the `ask` field → auditor answers → 5 letters, no LLM column mapping.

| #   | Step                                                                                                     | Expected                                                                                                                                                                            | Result |
| --- | -------------------------------------------------------------------------------------------------------- | ----------------------------------------------------------------------------------------------------------------------------------------------------------------------------------- | ------ |
| D1  | Open the task pane                                                                                       | StatusBar green; **Source Documents** panel visible                                                                                                                                 | ✅ Pass |
| D2  | Add `ar_aging.csv` (kind `ledger`)                                                                       | Row appears; green ● fresh                                                                                                                                                          | ✅ Pass |
| D3  | Add `letter_template.docx` (kind `template`)                                                             | Row appears; shows "Required merge fields: AccountName, AccountRef, …" (all-unbound, legacy summary)                                                                                | ✅ Pass |
| D4  | Click **Configure** on the template row                                                                  | **Template Parameters** panel expands inline; all 10 placeholders listed, each with `— select source —`; **Save Bindings** disabled                                                 | ✅ Pass |
| D5  | Set `AccountName` → _From column_, column `account_name`                                                 | Column input/dropdown appears                                                                                                                                                       | ✅ Pass |
| D6  | Set `AccountRef` → _From column_, column `account_ref`                                                   | Same                                                                                                                                                                                | ✅ Pass |
| D7  | Set `Address` → _From column_, column `address`                                                          | Same                                                                                                                                                                                | ✅ Pass |
| D8  | Set `ContactName` → _From column_, column `contact_name`                                                 | Same                                                                                                                                                                                | ✅ Pass |
| D9  | Set `Balance` → _From column_, column `balance`, format _Currency ($#,##0.00)_                           | Format dropdown shows; currency selected                                                                                                                                            | ✅ Pass |
| D10 | Set `AuditFirmName` → _Constant_, value `Mills & Reeve LLP`                                              | Constant text input visible; value entered                                                                                                                                          | ✅ Pass |
| D11 | Set `BalanceAsOfDate` → _Constant_, value `December 31, 2025`                                            | Same                                                                                                                                                                                | ✅ Pass |
| D12 | Set `LetterDate` → _Date today ± N_, offset `0`                                                          | Offset input shows                                                                                                                                                                  | ✅ Pass |
| D13 | Set `ConfirmationDeadline` → _Date today ± N_, offset `30`                                               | Same                                                                                                                                                                                | ✅ Pass |
| D14 | Set `ConfirmationReplyEmail` → _Ask me_, prompt text `What reply-to email should the confirmations use?` | Prompt text input shows                                                                                                                                                             | ✅ Pass |
| D15 | Observe **Save Bindings** button after D14                                                               | Button now **enabled**; unbound warning gone                                                                                                                                        | ✅ Pass |
| D16 | Click **Save Bindings**                                                                                  | Request fires; panel shows "Bindings saved."                                                                                                                                        | ✅ Pass |
| D17 | `GET /api/files/{id}/bindings` in browser devtools                                                       | Response `schemaVersion:2`; 10 fields with configured sources; no `unbound` source present                                                                                          | ✅ Pass |
| D18 | Observe registered-file summary in the chat context                                                      | Template row now shows binding summary, e.g. `AccountName←col:account_name, Balance←col:balance($), AuditFirmName←const, ConfirmationDeadline←today+30, ConfirmationReplyEmail←ASK` | ✅ Pass |
| D19 | Type _"Generate confirmation letters for all AR accounts above materiality"_ → Send                      | Agent sees "binding-driven" in the file summary; uses prompt v4; **does not** map columns itself; calls tool with only `template_file_id`                                           | ✅ Pass |
| D20 | Observe tool call arguments (backend log or devtools)                                                    | `template_file_id` present; **no** `fields[]` block; **no** `letter_date`                                                                                                           | ✅ Pass |
| D21 | Observe agent response                                                                                   | Agent asks in plain text for the reply-to email (`ConfirmationReplyEmail`); `CompletedWithMessage`; no letters generated                                                            | ✅ Pass |
| D22 | Confirm nothing generated                                                                                | No `LetterGenerationCard`; output folder unchanged; no new `document_generated` audit entries                                                                                       | ✅ Pass |
| D23 | In the **same** chat, answer _"Use confirmations@millsreeve.example as the reply email"_ → Send          | Agent retries the tool with `ask_answers: [{name:"ConfirmationReplyEmail", value:"confirmations@millsreeve.example"}]`                                                              | ✅ Pass |
| D24 | Generation runs                                                                                          | `LetterGenerationCard` shows "5 letters generated · 0 skipped"; 5 account rows listed                                                                                               | ✅ Pass |
| D25 | Open one `.docx` in Word                                                                                 | No `{{...}}` tokens remain; `AuditFirmName` = "Mills & Reeve LLP"; `Balance` formatted as `$25,000.00`; `ConfirmationReplyEmail` = "confirmations@millsreeve.example"               | ✅ Pass |
| D26 | Verify `ConfirmationDeadline`                                                                            | Reads a date 30 days from today in "Month D, YYYY" format                                                                                                                           | ✅ Pass |
| D27 | Verify `LetterDate`                                                                                      | Reads today's date in "Month D, YYYY" format                                                                                                                                        | ✅ Pass |
| D28 | Verify `BalanceAsOfDate`                                                                                 | Reads "December 31, 2025" (the constant)                                                                                                                                            | ✅ Pass |
| D29 | Verify accounts selected                                                                                 | Same 5 accounts as Phase 3 Part A: Acme Corp, Beta Industries, Delta Ltd, Zeta Corp, Theta Global (≥ $5,000); Gamma Partners, Epsilon LLC, Eta Services excluded                    | ✅ Pass |
| D30 | Re-run the same prompt with the same ask answer                                                          | Identical 5 files re-generated; `file_hash` values match the first run exactly (determinism)                                                                                        | ✅ Pass |
| D31 | Change `AuditFirmName` binding to `Deloitte & Touche LLP`; Save; re-run                                  | 5 new letters generated; `AuditFirmName` field reads "Deloitte & Touche LLP"; all other fields unchanged                                                                            | ✅ Pass |

---

## Part E — Panel validation gate

> Validates the inline Save gate: disabled until every placeholder has a source. Generation
> never reaches the backend with an unbound field.

| #   | Step                                                                 | Expected                                                                                                                                 | Result |
| --- | -------------------------------------------------------------------- | ---------------------------------------------------------------------------------------------------------------------------------------- | ------ |
| E1  | Remove the template and re-add it (forces a fresh all-unbound state) | **Configure** opens with all fields at `— select source —`; **Save Bindings** disabled; "All fields must have a source…" warning visible | ✅ Pass |
| E2  | Bind 9 of 10 fields; leave one as `— select source —`                | Save button remains disabled regardless of which field is left unbound                                                                   | ✅ Pass |
| E3  | Bind the 10th field                                                  | Save button becomes enabled; warning disappears                                                                                          | ✅ Pass |
| E4  | Click **Save Bindings**                                              | Panel shows "Bindings saved."                                                                                                            | ✅ Pass |
| E5  | Click **Close** on the template row                                  | Panel collapses                                                                                                                          | ✅ Pass |
| E6  | Click **Configure** again on the same row                            | Panel reopens with all previously saved sources intact (loaded via `GET /api/files/{id}/bindings`)                                       | ✅ Pass |

---

## Part F — API-level validation

> Tests the `PUT /api/files/{id}/bindings` server-side constraints directly via devtools or curl.

| #   | Step                                                                                                   | Expected                                                  | Result |
| --- | ------------------------------------------------------------------------------------------------------ | --------------------------------------------------------- | ------ |
| F1  | `PUT /api/files/{id}/bindings` with a field name not present in the live template (e.g. `"FakeField"`) | 400; error message names the invalid field                | ✅ Pass |
| F2  | `GET /api/files/{id}/bindings` for a non-template file id (e.g. the `ar_aging.csv` id)                 | 404                                                       | ✅ Pass |
| F3  | `PUT /api/files/{id}/bindings` with no `Authorization` header                                          | 401                                                       | ✅ Pass |
| F4  | `PUT /api/files/{id}/bindings` with a valid payload after F1                                           | 200; bindings updated; subsequent GET reflects the change | ✅ Pass |

---

## Part G — Audit trail for binding changes

| #   | Step                                                | Expected                                                                                                                                       | Result |
| --- | --------------------------------------------------- | ---------------------------------------------------------------------------------------------------------------------------------------------- | ------ |
| G1  | After saving bindings in Part D, inspect `audit.db` | `template_bindings_changed` entry present; `old_value` = SHA-256 of the before `schema_json`; `new_value` = SHA-256 of the after `schema_json` | ✅ Pass |
| G2  | `VerifyChain()`                                     | Returns `true`; chain not broken by the binding-change entry                                                                                   | ✅ Pass |
| G3  | Save bindings a second time (change one field)      | Second `template_bindings_changed` entry appended; `VerifyChain()` still true                                                                  | ✅ Pass |

---

## Part H — Back-compat: Phase 3 legacy path unaffected

> Ensures an existing all-unbound template still works via the old `fields[]` tool path and
> that all Phase 3 Part A–C steps remain green.

| #   | Step                                                                         | Expected                                                                                       | Result |
| --- | ---------------------------------------------------------------------------- | ---------------------------------------------------------------------------------------------- | ------ |
| H1  | Register a template that has never had bindings saved (fresh file)           | Source Documents shows "Required merge fields: …" (legacy text, **not** "binding-driven")      | ✅ Pass |
| H2  | Send _"Generate confirmation letters for all AR accounts above materiality"_ | Agent uses prompt v3 (not v4); calls tool with `fields[]` and `letter_date`; letters generated | ✅ Pass |
| H3  | Re-run Phase 3 Part A steps D1–D20                                           | All pass; no regression from Phase 3.5 changes                                                 | ✅ Pass |
| H4  | Restore `Letters:AuditFirmName` in config; restart backend                   | Part A passes with config-injected `AuditFirmName` as before                                   | ✅ Pass |

---

## Notes / Deviations

_No deviations._

## Sign-off

|                    |                                           |
| ------------------ | ----------------------------------------- |
| **Tester**         | Davit Meparishvili                        |
| **Date**           | 2026-06-22                                |
| **Platform**       | Windows desktop Excel                     |
| **Excel version**  | Microsoft 365                             |
| **Add-in version** | 1.0.0.0                                   |
