# Phase 3.5 Spec — Auditor-Configurable Template Parameters (Field Bindings)

> Executable specification for **Phase 3.5**, an extension of `PHASE_3_CONFIRMATION_LETTERS.md`.
> Lets the **auditor** configure, per template, where every `{{Placeholder}}` gets its value —
> a column in a registered file, a constant, a computed date, or an interactive "ask me" — so
> field/data mapping is owned by the auditor in the UI rather than hardcoded in `appsettings`
> and the system prompt. Moves merge-field resolution from **prompt-driven (best-effort)** to
> **binding-driven (deterministic)**.

**Parent design:** `../TECHNICAL_DESIGN.md` — §3.4, §4 (document generation), §6.10–§6.12, §8.1
**Predecessor spec:** `PHASE_3_CONFIRMATION_LETTERS.md` — all Phase 3 DoD items green
**Status:** Implemented and Windows E2E signed off; task checkboxes below are historical planning records
**Date:** 2026-06-21

---

## 0. The demo that defines "done"

Register `ar_aging.csv` (ledger) and `letter_template.docx` (template) →
open the new **Template Parameters** panel for the template → the panel lists all 10 discovered
placeholders, each with a **source dropdown**; the auditor sets:
`AccountName → column account_name`, `Balance → column balance (currency)`,
`AuditFirmName → constant "Mills & Reeve LLP"`, `ConfirmationDeadline → today + 30 days`,
`ConfirmationReplyEmail → ask me` →
type _"Generate confirmation letters for all AR accounts above materiality"_ →
the backend **resolver** fills every bound field deterministically from the aging rows, constants,
and dates; the only field still missing is the `ask` one, so the agent asks
_"What reply-to email should the confirmations use?"_ → auditor answers in chat →
5 byte-deterministic `.docx` files are generated, every field populated from the **auditor's
bindings**, with **no change to `appsettings` and no prompt edits**.

Re-running with the same bindings produces byte-identical output. Changing a binding (e.g.
`AuditFirmName` constant) and re-running changes only that field. The same mechanism works for a
brand-new template the auditor uploads with arbitrary `{{Fields}}` — no code change required.

Everything in this spec exists to make that demo true, testable, and not a prototype.

---

## 1. Scope

### 1.1 In scope (Phase 3.5)

| Area | Deliverable |
|---|---|
| Binding model | `TemplateBinding` (placeholder → source); `BindingSource` enum: `column`, `const`, `today`, `ask` (+ optional `offsetDays`, `format`) |
| `schema_json` v2 | Template `schema_json` carries bindings; **back-compatible** reader accepts the legacy flat form (treated as all-`unbound`) |
| `MergeFieldResolver` | Deterministically builds per-letter `merge_fields` from rows + bindings + engagement context; returns the list of unresolved `ask` fields |
| Data-source binding | Optional template-level binding of *which* registered file + filter supplies the rows, so the resolver can run the query itself (full data independence; §4.4) |
| Tool integration | `generate_confirmation_letters` uses the resolver; the agent supplies only intent + `ask` answers, not hand-mapped fields |
| API | `GET/PUT /api/files/{id}/bindings` (read/update a template's bindings) |
| Add-in | **Template Parameters** panel: discovered placeholders + per-field source editor; validation (every placeholder must have a source before generation) |
| Prompt v4 | Agent is told bindings exist; its job narrows to selection + collecting `ask` answers; it no longer hand-maps columns |
| Config back-compat | `LettersOptions` constants (`AuditFirmName`, etc.) become *defaults* a binding can reference, not the only mechanism |
| Tests | Resolver suite, schema_json back-compat suite, tool suite, API suite, add-in jest, E2E |

### 1.2 Out of scope (do not build yet)

- Conditional/branching bindings, per-row formulas, or a full expression language (a fixed set of sources only)
- Multiple data sources joined within one template (single bound aging file per run)
- Template editing/authoring inside the add-in (templates are still authored in Word)
- Localisation of date/number formats beyond a small fixed `format` set (`currency`, `date`, `raw`)
- Persisting `ask` answers across sessions (still session-scoped per Option A)
- Email dispatch, PDF, Excel in-cell (unchanged from Phase 3 §1.3)

---

## 2. Fixed decisions (continuing Phase 3 D-numbering)

| # | Decision | Rationale |
|---|---|---|
| D41 | **Bindings stored in the template's existing `schema_json`** (no new DB column, no migration). New object form `{ "schemaVersion": 2, "fields": [ {name, source, …} ] }`; the legacy array form is read as all-`unbound` | Migration-free; avoids colliding with Phase 4's planned migrations v3/v4; `schema_json` already belongs to the file row |
| D42 | **Resolution is deterministic and server-side** in `MergeFieldResolver`; the LLM never maps a column to a placeholder | Every Phase 3 field failure was the model mis-mapping/omitting a field; bindings remove that class of error |
| D43 | **Four binding sources only:** `column` (from a registered file row), `const` (literal), `today` (with optional `offsetDays`), `ask` (interactive) | Covers the real Phase 3 cases (columns, firm name, dates, reply email) without a formula engine |
| D44 | **`ask` reuses the Option-A conversation flow** — an unresolved `ask` field makes the agent ask in plain text; the answer is read from conversation history on the next turn | Reuses what already works; no new state machine |
| D45 | **Unbound placeholder = hard error before generation** (the panel blocks it; the tool returns a validation error). No silent blanks | A blank merge field on a sent confirmation is professional-liability risk (§8) |
| D46 | **`LettersOptions` constants become referenceable defaults**, not a parallel mechanism; a `const` binding may inline a value or reference `Letters:AuditFirmName` | Keeps existing config working; bindings are the new source of truth |
| D47 | **Bindings are auditable** — a binding change appends a `template_bindings_changed` audit entry (file_id, before/after hash) to the existing hash chain | §6.11 tamper-evident trail; bindings affect generated output, so they must be in the chain |
| D48 | **Data-source binding is optional.** If set, the resolver runs the bound query via `SqlGuard`+DuckDB; if unset, the agent supplies the selected rows | Lets the auditor opt into full data independence without forcing it for ad-hoc runs |

---

## 3. Repository layout (additions)

```
AuditorCopilot/
  specs/
    PHASE_3_5_TEMPLATE_BINDINGS.md        ← this file
  src/backend/
    AuditorCopilot.Core/
      LetterGeneration/
        TemplateBinding.cs                 ← {Name, Source, Ref?, Value?, OffsetDays?, Format?, AskPrompt?}
        TemplateBindingSet.cs              ← parse/serialize schema_json v2 + legacy back-compat
        MergeFieldResolver.cs              ← rows + bindings + context → merge_fields + unresolved asks
    AuditorCopilot.Infrastructure/
      Files/
        SourceFileRegistry.cs              ← read/write bindings in schema_json; GetBindings/SetBindings
      Letters/
        GenerateConfirmationLettersTool.cs ← call the resolver; require asks before generate
    AuditorCopilot.Backend/
      Api/
        FilesController.cs                 ← GET/PUT /api/files/{id}/bindings
  src/addin/src/
    taskpane/
      TemplateParametersPanel.tsx          ← per-field source editor
  tests/
    AuditorCopilot.Core.Tests/LetterGeneration/
      MergeFieldResolverTests.cs
      TemplateBindingSetTests.cs           ← incl. legacy schema_json back-compat
    AuditorCopilot.Infrastructure.Tests/Files/
      SourceFileRegistryBindingsTests.cs
    fixtures/golden/confirmation_letters/
      letter_template.bindings.json        ← golden binding set for the demo template
```

Dependency rule unchanged: `Backend → Infrastructure → Core`.

---

## 4. Component specifications

### 4.1 Binding model (`Core/LetterGeneration/TemplateBinding.cs`)

```csharp
public enum BindingSource { Unbound, Column, Const, Today, Ask }

public sealed record TemplateBinding(
    string Name,            // placeholder, e.g. "AccountName"
    BindingSource Source,
    string? Ref = null,     // column name (Column) or config key (Const referencing config)
    string? Value = null,   // literal (Const)
    int? OffsetDays = null, // Today
    string? Format = null,  // "currency" | "date" | "raw"
    string? AskPrompt = null);
```

`TemplateBindingSet` holds the set for one template and (de)serializes `schema_json`:
- **v2 (object)**: `{ "schemaVersion": 2, "fields": [ { "name": "...", "source": "column", "ref": "..." }, … ] }`
- **legacy (array)**: `["AccountName", …]` or `[{"Name":…,"DuckDbType":"placeholder"}]` → every field becomes `Unbound`.

The registry always populates `SourceFileRecord.SchemaColumns` (names) as today for back-compat, and additionally exposes `Bindings`.

### 4.2 `MergeFieldResolver` (`Core/LetterGeneration/MergeFieldResolver.cs`)

```csharp
public sealed record ResolveContext(
    DateOnly Today,
    IReadOnlyDictionary<string,string> ConfigConstants, // Letters:* defaults a Const may reference
    IReadOnlyDictionary<string,string> AskAnswers);      // from conversation history

public sealed record ResolveResult(
    IReadOnlyList<IReadOnlyDictionary<string,string>> Letters, // one merge_fields map per row
    IReadOnlyList<string> UnresolvedAsks,                       // ask-fields with no answer yet
    IReadOnlyList<string> Errors);                              // unbound fields, bad column refs, etc.

public ResolveResult Resolve(
    TemplateBindingSet bindings,
    IReadOnlyList<IReadOnlyDictionary<string,string>> rows,     // one per qualifying account
    ResolveContext ctx);
```

Rules:
- `Column` → `rows[i][Ref]`; missing column → error. `Format=currency` applies `$#,##0.00`; `date` normalises; `raw` passes through.
- `Const` → `Value` if set, else `ctx.ConfigConstants[Ref]`; neither → error.
- `Today` → `ctx.Today.AddDays(OffsetDays ?? 0)` formatted human-readable.
- `Ask` → `ctx.AskAnswers[Name]` if present, else added to `UnresolvedAsks` (not an error — drives the question).
- `Unbound` → error (D45).
- Deterministic: same inputs → identical output (supports the byte-identical re-run check).

### 4.3 `generate_confirmation_letters` changes

The tool resolves before generating:
1. Load the template's `TemplateBindingSet` (live file + stored bindings).
2. Obtain rows: from the agent's supplied rows, or (D48) run the bound data-source query via `SqlGuard`.
3. `MergeFieldResolver.Resolve(...)`.
4. If `Errors` → `validation_errors` (R4 re-prompt). If `UnresolvedAsks` → return a structured "needs input" result so the agent asks the user (plain text) and the run ends `CompletedWithMessage`; the answer arrives next turn via history.
5. Else generate exactly as Phase 3 (`DocumentGenerator` unchanged).

The tool's argument schema shrinks: the agent supplies `template_file_id`, the selected rows (or relies on the bound query), and any `ask` answers — it no longer hand-maps placeholder names (D42).

### 4.4 Data-source binding (optional, D48)

A template-level binding: `{ "dataSource": { "fileId": "...", "filter": "normalize_amount(CAST(balance AS VARCHAR)) > :materiality" } }`. When set, the resolver runs the guarded query itself, parameterised by the materiality threshold, and feeds the rows in — giving full field+data independence with the LLM only orchestrating. When unset, falls back to agent-supplied rows.

### 4.5 `RegisteredFileSummary` changes

Template rows render each placeholder **with its binding** so both the auditor and the agent see the plan, e.g.:
```
- letter_template.docx [kind: template] id: <uuid>
  Fields: AccountName←col:account_name, Balance←col:balance($), AuditFirmName←const,
          ConfirmationDeadline←today+30, ConfirmationReplyEmail←ASK, …
```

### 4.6 API (`FilesController`)

- `GET /api/files/{id}/bindings` → the template's `TemplateBindingSet` (404 if not a template).
- `PUT /api/files/{id}/bindings` → replace bindings; validates every name matches a live placeholder; appends `template_bindings_changed` audit entry (D47).

### 4.7 Add-in **Template Parameters** panel

Opened from a template row in `SourceDocumentList`. Lists discovered placeholders; per field a source dropdown (*From column / Constant / Date today±N / Ask me*); column dropdown is populated from the bound aging file's columns. Inline validation: **Generate disabled until every field has a source.** Save → `PUT …/bindings`.

### 4.8 System prompt v4

Extends v3: "Merge fields are resolved from the template's configured bindings — do **not** map columns to placeholders yourself. Select the qualifying accounts and, if the tool reports an unresolved `ask` field, ask the user for it in plain text, then proceed." Removes the per-field engagement-values block (now binding-driven).

### 4.9 Config back-compat

`Letters:AuditFirmName` / `BalanceAsOfDate` / `ConfirmationReplyEmail` / `ConfirmationDeadlineDays` remain valid and are exposed to the resolver as `ConfigConstants`, so a `Const` binding can reference them (`source:const, ref:Letters:AuditFirmName`). Existing engagements keep working; bindings supersede where present.

---

## 5. Golden dataset (fixtures)

- `letter_template.bindings.json` — the demo binding set covering all 10 placeholders (5 `column`, 3 `const`, 1 `today+offset`, 1 `ask` = `ConfirmationReplyEmail`).
- Reuse the Phase 3 `ar_aging.csv` and `letter_template.docx` unchanged.
- `expected_merge_fields.json` becomes the resolver's expected output for the 5 qualifying rows given the golden bindings (deterministic).

---

## 6. Test plan

| Suite | Cases (minimum) |
|---|---|
| **TemplateBindingSet** (Core) | parse v2 object; parse legacy array → all `Unbound`; parse legacy `SchemaColumn[]` → all `Unbound`; round-trip serialize; reject unknown source; name-not-a-placeholder rejected |
| **MergeFieldResolver** (Core) | column map (with currency/date/raw format); missing column → error; const literal; const-from-config; today / today+N; ask present → filled; ask absent → in `UnresolvedAsks` (not error); unbound → error; determinism (same inputs → identical) |
| **Registry bindings** (Infra) | GetBindings on legacy template → all Unbound; SetBindings persists + reloads; SetBindings on non-template → error; bindings change appends `template_bindings_changed`; `VerifyChain()` true |
| **Tool** (Infra) | bound happy path → 5 letters, no LLM mapping; unresolved ask → needs-input result (no generation); unbound field → validation error; live-template re-scan still authoritative (Phase 3 regression) |
| **API** (Backend) | GET/PUT bindings; PUT with a name that isn't a placeholder → 400; auth required; non-template id → 404 |
| **Add-in** (jest) | panel lists placeholders; Generate disabled until all sourced; column dropdown from bound file; PUT called on save |
| **E2E** | §0 demo on Windows + Mac; appended to `PHASE_3_E2E_RESULTS.md` as Part D |

Determinism check (same bindings → identical `file_hash`) fails the build on drift. All Phase 1–3 suites stay green.

---

## 7. Task list

> IDs `T-35x` (Phase 3 ended at T-345). Size S ≈ ≤1 day, M ≈ 2–4 days.

- [ ] **T-351 · S** `TemplateBinding` + `TemplateBindingSet` with v2 + legacy back-compat parsing/serialization. *Acceptance:* TemplateBindingSet suite green.
- [ ] **T-352 · M · deps T-351** `MergeFieldResolver` per §4.2. *Acceptance:* resolver suite green incl. determinism.
- [ ] **T-353 · S · deps T-351** `SourceFileRegistry.GetBindings/SetBindings` in `schema_json`; `template_bindings_changed` audit entry. *Acceptance:* registry-bindings suite green; chain verifies.
- [ ] **T-354 · M · deps T-352, T-353** Wire resolver into `GenerateConfirmationLettersTool`; needs-input (ask) path; keep live-template validation. *Acceptance:* tool suite green.
- [ ] **T-355 · S · deps T-353** `GET/PUT /api/files/{id}/bindings`. *Acceptance:* API suite green.
- [ ] **T-356 · M · deps T-355** `TemplateParametersPanel` add-in. *Acceptance:* jest green; Generate gated on full binding.
- [ ] **T-357 · S · deps T-354** Prompt v4 + `RegisteredFileSummary` binding rendering; agent stops hand-mapping. *Acceptance:* live smoke: agent selects accounts, resolver fills fields, asks only the `ask` field.
- [ ] **T-358 · S · deps T-354** (D48) optional data-source binding + resolver-run query. *Acceptance:* run with only `{template_file_id}` + ask-answer generates 5 letters.
- [ ] **T-359 · S · deps all** E2E Part D + README + close-out.

Critical path: **T-351 → T-352 → T-354 → T-357 → T-359**.

---

## 8. Definition of done

1. §0 demo passes live on Windows and Mac: auditor sets bindings in the panel, generates 5 correct letters, asked only for the `ask` field, with no `appsettings`/prompt changes.
2. Resolver is deterministic (same bindings + rows → identical `file_hash`); drift fails the build.
3. Legacy templates (flat `schema_json`) still load — all fields `Unbound`, and the panel prompts the auditor to bind them; no crash, no migration.
4. An unbound placeholder cannot reach generation (panel-gated + tool-validated).
5. Binding changes appear in the audit chain (`template_bindings_changed`); `VerifyChain()` true.
6. The agent no longer hand-maps columns to placeholders (verified: a deliberately mis-named column in a `column` binding fails in the resolver with a clear error, not silently in the letter).
7. All Phase 1–3 suites remain green.

---

## 9. Risks

| Risk | Watch-for / fallback |
|---|---|
| `schema_json` shape change breaks existing readers | Back-compat reader (D41) + `TemplateBindingSet` round-trip tests; readers go through one parser |
| Auditors leave fields unbound and are confused | Panel blocks Generate and lists unbound fields; tool returns explicit validation error |
| Data-source binding (D48) re-introduces SQL injection surface | Reuse `SqlGuard`; filter is parameterised (`:materiality`), not free SQL; same allow-list |
| Date/number `format` drift across cultures | Fixed `InvariantCulture` formats; small enum only; note in ADR |
| Scope creep toward a formula engine | D43 fixes the four sources; anything richer is a separate phase |

---

## 10. Contract notes for Phase 4 (RAG) and beyond

- The binding model generalises to **any** document template (engagement letters, management reps); Phase 4+ verticals reuse `MergeFieldResolver` unchanged.
- `schema_json` v2 is the pattern for storing per-file structured metadata without a migration — Phase 4 document metadata can follow it.
- `MergeFieldResolver`'s `ask` path is the reusable hook for any future "agent needs an input it can't derive" flow.
