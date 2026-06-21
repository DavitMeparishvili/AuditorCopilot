# Phase 3 Spec — Vertical B: Confirmation Letters

> Executable specification for **Phase 3** of `TECHNICAL_DESIGN.md` (v0.3, §13 Phase 3).
> Extends the reconciliation infrastructure into the first **document generation** vertical:
> batch headless `.docx` confirmation letters from an AR/AP aging file, via OpenXML — no
> Word UI, no Office.js, no cloud upload. Every generated file is hash-tracked and audit-logged.

**Parent design:** `../TECHNICAL_DESIGN.md` — §3.4, §4.1, §6.10, §6.11, §6.12, §8.1, §8.2 (M3, M5), §13 Phase 3
**Predecessor spec:** `PHASE_2_RECONCILIATION.md` — all Phase 2 DoD items must be green before starting here
**Status:** Ready for execution (blocked only by Phase 2 close-out — T-245)
**Date:** 2026-06-21

---

## 0. The demo that defines "done"

Register an AR aging file (`ar_aging.csv`) and a letter template (`letter_template.docx`) in the add-in's Source Documents panel →
type _"Generate confirmation letters for all AR accounts above materiality"_ →
agent queries the aging file via DuckDB (applying `normalize_amount`), filters accounts above the
configured materiality threshold, then calls `generate_confirmation_letters` →
backend generates one `.docx` per qualifying account (5 in the fixture), writes files to the
output folder, logs a `document_generated` audit entry per file →
`GeneratedDocumentList` renders 5 rows (account name, balance, path, copy-path button) →
`VerifyChain()` passes with the new entries; re-running the same prompt produces byte-identical
output files (determinism).

Everything in this spec exists to make that demo true, testable, and not a prototype.

---

## 1. Scope

### 1.1 In scope (Phase 3)

| Area | Deliverable |
|---|---|
| Template registration | `kind = "template"` added to source-file registry; `TemplateEngine.GetPlaceholders` replaces `SchemaInspector.Describe` for template files; placeholder list stored as `schema_json` |
| `TemplateEngine` | OpenXML SDK `.docx` merge: run-consolidation pass, `{{FieldName}}` replacement, placeholder scanning, output path sanitization |
| `generate_confirmation_letters` tool | Terminal tool (parallel to `emit_proposals`): validates merge fields, calls `DocumentGenerator`, returns `{generated, skipped, documents[]}` |
| `DocumentGenerator` | Orchestrates per-account generation: template merge → SHA-256 hash → audit entry → `generated_documents` row → progress narration |
| DB migration v2 | `generated_documents` table (append-only, protected by trigger); `document_generated` audit entry type participates in hash chain |
| `RunStatus.DocumentsGenerated` | New terminal state (parallel to `ProposalsReady`); `documentsGenerated` SignalR event |
| API | `GET /api/letters/documents` (list by run_id or all), `GET /api/letters/documents/{docId}/content` (raw bytes for preview) |
| Add-in | `GeneratedDocumentList` panel; `LetterGenerationCard` (progress + post-run summary); `documentsGenerated` event handler |
| System prompt v3 | Aging-file query instructions, materiality filter, merge-field instructions, template placeholder reference |
| Tests | TemplateEngine suite, DocumentGenerator suite (golden letters), agent-loop suite (mocked), API suite, add-in jest suite, E2E script |

### 1.2 Prerequisites (from Phase 2 — all DoD items must be green)

| Phase 2 output | What Phase 3 builds on |
|---|---|
| T-202 `MigrationRunner` + `schema_migrations` | Phase 3 adds `generated_documents` as migration v2 via the same runner — never edit v1 |
| T-211 `AccountingFormatNormalizer` + `normalize_amount` UDF | AR aging balance column normalized at query time, same as reconciliation |
| T-212 `SqlGuard` extensions | `read_csv_auto`, `read_xlsx`, `read_parquet` allow-listed — aging file queries already guarded |
| T-221 `SourceFileRegistry` + `POST /api/files` | Template registration reuses the same endpoint; `kind` enum extended |
| T-131/T-132 Audit log hash chain | `document_generated` entry type added to the existing chain |
| T-141–T-146 API host + security | New `LettersController` mounts on the same host; same auth middleware |
| T-151–T-155 Add-in + Zustand store | New panels extend the existing task pane layout |

### 1.3 Explicitly out of scope (do not build, even if tempting)

- Email dispatch or delivery tracking (drafts only — §14 Q4)
- Word task-pane add-in (live in-document diff/ghost-writing — Release 2, §3.4)
- PDF generation (`.docx` only in Phase 3)
- Excel in-cell letter or statement generation (Phase 3+ if needed)
- RAG / document indexing (Phase 4)
- Skills registry, model switcher, OS-keychain key storage (Phase 5)
- Electron hub, login items, attach-or-spawn (Phase 6)
- Installers, signing, auto-update (Phase 7)
- Batch `/generate` server polling or streaming per-file events (generation is synchronous within the tool call — D37)
- In-app letter preview (browser-rendered `.docx`) — copy-path + OS open is sufficient for Phase 3

---

## 2. Fixed decisions for Phase 3 (do not re-litigate during execution)

| # | Decision | Rationale / source |
|---|---|---|
| D31 | **OpenXML SDK** (`DocumentFormat.OpenXml` NuGet, `DocumentFormat.OpenXml.Framework`) for `.docx` generation; no third-party template engine (Scriban, Razor, etc.); no COM interop | Self-contained, cross-platform, no Word install required; §6.12 |
| D32 | **Merge-field syntax:** `{{FieldName}}` placeholders in template text; PascalCase field names; case-sensitive replacement; run-consolidation pass applied per paragraph before replacement (§4.2) | Word frequently splits placeholder tokens across `<w:r>` runs; consolidation is the robust fix |
| D33 | **Template registered via `POST /api/files` with `kind = "template"`**; no separate template-management endpoint; `TemplateEngine.GetPlaceholders(path)` populates `schema_json` at registration (list of placeholder names, not column types) | Reuses Phase 2 registry; the agent gets the placeholder list from the registered-file summary block already in the prompt |
| D34 | **Output folder:** `Letters:OutputFolder` config key; defaults to `{EngagementRoot}/letters/output/`; created on first generation if absent; output paths must be inside the engagement root (same canonicalization as `SqlGuard`) — never write outside the root | §8.1 data custody; §8.2 M1 path canonicalization |
| D35 | **File naming:** `{SanitizedAccountRef}_{SanitizedAccountName}_{LetterDate}.docx`; sanitize replaces `[^a-zA-Z0-9_-]` with `_`; truncate to 200 chars; if a file already exists at the path, overwrite (determinism — same run re-generates identical output) | Auditor should be able to identify the file from its name alone; overwrite keeps re-runs clean |
| D36 | **`generated_documents` table is append-only** — no UPDATE/DELETE paths exist in code; protected by SQLite trigger (`BEFORE UPDATE/DELETE … RAISE(ABORT)`) matching the audit log pattern (T-131) | §6.11 tamper-evident trail; §6.12 headless generation |
| D37 | **`generate_confirmation_letters` is a terminal tool** (like `emit_proposals`): calling it ends the agent run with `RunStatus.DocumentsGenerated`; generation is synchronous within the tool call; each file emits a `runStatus` narration before being written | Keeps the flow linear and auditable; no streaming partial-results complexity in Phase 3 |
| D38 | **No email dispatch** — letters are draft files on disk; the UI exposes path and copy-to-clipboard; the auditor opens them in Word and sends them manually (§14 Q4) | Delivery tracking is post-v1; wrong letter sent = professional liability |
| D39 | **Materiality threshold** reuses `Reconciliation:MaterialityThreshold`; if `null` (unconfigured), the agent is instructed to ask the user to specify a threshold before generating; no separate `Letters:MaterialityThreshold` in Phase 3 | One engagement-level threshold covers both verticals; avoids conflicting thresholds |
| D40 | **Letter generation initiated via `POST /api/audit/chat`** (same as reconciliation); new endpoints are read-only: `GET /api/letters/documents` (list) and `GET /api/letters/documents/{docId}/content` (bytes for preview); no new "start generation" endpoint | Consistent with the rest of the API; the agent is the only generation initiator |

---

## 3. Repository layout (additions to Phase 2)

```
AuditorCopilot/
  specs/
    PHASE_3_CONFIRMATION_LETTERS.md    ← this file
  docs/
    ADR-003-phase3-openxml-template.md ← in-task decisions (T-345)
  src/
    backend/
      AuditorCopilot.Core/
        LetterGeneration/
          TemplateEngine.cs              ← OpenXML merge; §4.2
          TemplateField.cs              ← placeholder name + validation
          GenerateConfirmationLettersTool.cs ← terminal tool; §4.3
          DocumentGenerationResult.cs   ← {GeneratedCount, SkippedCount, Documents[]}
          LetterAccount.cs              ← {MergeFields: Dict<string, string>}
          RunStatus.cs                  ← add DocumentsGenerated to existing enum
        Prompts/
          agent-system-v3.md            ← Phase 3 additions; §4.8
      AuditorCopilot.Infrastructure/
        Letters/
          DocumentGenerator.cs          ← per-account orchestration; §4.4
          GeneratedDocumentStore.cs     ← writes generated_documents + audit entries; §4.5
          GeneratedDocument.cs          ← row model
      AuditorCopilot.Backend/
        Controllers/
          LettersController.cs          ← GET /api/letters/documents; §4.6
  tests/
    AuditorCopilot.Core.Tests/
      LetterGeneration/
        TemplateEngineTests.cs
        GenerateConfirmationLettersToolTests.cs (mocked ILlmGateway)
    AuditorCopilot.Infrastructure.Tests/
      Letters/
        DocumentGeneratorTests.cs       ← golden-letter tests
        GeneratedDocumentStoreTests.cs
    AuditorCopilot.Backend.Tests/
      (LettersController cases added to existing WebApplicationFactory suite)
    fixtures/
      golden/
        confirmation_letters/
          ar_aging.csv                  ← 8 accounts; §5
          letter_template.docx          ← 8 merge fields; §5
          expected_merge_fields.json    ← per-account expected field values; §5
          expected_above_materiality.json ← 5 accounts at $5,000 threshold
  src/addin/src/
    taskpane/
      GeneratedDocumentList.tsx         ← §4.7
      LetterGenerationCard.tsx          ← §4.7
```

Dependency rule unchanged: `Backend → Infrastructure → Core`. `Core` still has zero ASP.NET refs.

---

## 4. Component specifications

### 4.1 Template registration (extension to `SourceFileRegistry`)

**`kind` enum** — add `"template"` alongside `"ledger"`, `"bank"`, `"invoice"`, `"other"`.

**Registration logic for `kind = "template"`** — different from structured files: instead of `SchemaInspector.Describe(path)` (which runs a DuckDB `DESCRIBE` query), call `TemplateEngine.GetPlaceholders(path)` → returns `IReadOnlySet<string>` of placeholder names. Stored as `schema_json: ["AccountName", "Balance", "Address", ...]`. File hash computed identically (SHA-256 of bytes).

**`schema_json` format for templates:**
```jsonc
// source_files.schema_json for a template:
["AccountName", "AccountRef", "Balance", "Address", "ContactName",
 "LetterDate", "AuditFirmName", "ConfirmationDeadline"]
// (ordered: alphabetical, for determinism)
```

**Template placeholder summary in the registered-file block** (system prompt at run start):
```
- letter_template.docx [kind: template]
  path: "M:\Audits\ClientX\letter_template.docx"
  Required merge fields: AccountName, AccountRef, Address, AuditFirmName,
                         Balance, ConfirmationDeadline, ContactName, LetterDate
```

**Validation on registration:** if `GetPlaceholders` returns an empty set, registration succeeds but logs a warning: `"Template contains no {{FieldName}} placeholders — confirm the template file is correct."` Not a fatal error (the template may use a different substitution system later).

### 4.2 `TemplateEngine` (`Core/LetterGeneration/TemplateEngine.cs`)

```csharp
public sealed class TemplateEngine
{
    // Scan a template for all {{FieldName}} placeholder names.
    // Returns ordered (alphabetical) set of names for determinism.
    public IReadOnlySet<string> GetPlaceholders(string templatePath)
    {
        using var doc = WordprocessingDocument.Open(templatePath, isEditable: false);
        var allText = ConcatenateBodyText(doc);     // see consolidation below
        return ExtractPlaceholderNames(allText);     // regex: \{\{([A-Za-z][A-Za-z0-9_]*)\}\}
    }

    // Generate one .docx by merging fields into a copy of the template.
    // Returns the output path. Throws TemplateValidationException if a required field is missing.
    public string Generate(
        string templatePath,
        IReadOnlyDictionary<string, string> fields,
        string outputPath)
    {
        // 1. Validate: every placeholder in the template must exist in fields.
        var required = GetPlaceholders(templatePath);
        var missing  = required.Except(fields.Keys).ToList();
        if (missing.Any())
            throw new TemplateValidationException($"Missing merge fields: {string.Join(", ", missing)}");

        // 2. Copy template to outputPath (never modify the original).
        File.Copy(templatePath, outputPath, overwrite: true);

        // 3. Open the copy for editing.
        using var doc = WordprocessingDocument.Open(outputPath, isEditable: true);
        var body = doc.MainDocumentPart!.Document.Body!;

        // 4. Run-consolidation pass: for each paragraph, merge adjacent text runs
        //    that carry identical rPr (run properties) so {{FieldName}} tokens that
        //    Word split across run boundaries are reassembled into a single <w:t> node.
        foreach (var para in body.Descendants<Paragraph>())
            ConsolidateRuns(para);

        // 5. Replace {{FieldName}} in every <w:t> text node, including headers/footers.
        foreach (var part in AllTextParts(doc))
            foreach (var textNode in part.RootElement!.Descendants<Text>())
                foreach (var (key, value) in fields)
                    textNode.Text = textNode.Text.Replace($"{{{{{key}}}}}", value);

        // 6. Save.
        doc.MainDocumentPart.Document.Save();
        return outputPath;
    }

    // ConsolidateRuns: within one paragraph, merge adjacent <w:r> elements whose
    // <w:rPr> XML is identical (or both absent). The merged text goes into the
    // first run; subsequent runs are removed. Preserves non-run elements (bookmarks,
    // field codes, etc.) as barriers — only consecutive same-rPr runs are merged.
    private static void ConsolidateRuns(Paragraph para) { ... }

    // AllTextParts: yields MainDocumentPart + all HeaderParts + all FooterParts
    // so replacements happen everywhere, not just the body.
    private static IEnumerable<OpenXmlPart> AllTextParts(WordprocessingDocument doc) { ... }
}

public sealed class TemplateValidationException(string message) : Exception(message);
```

**Key invariants:**
- `Generate` never modifies the source template file — always copies first.
- `ConsolidateRuns` is idempotent (safe to call multiple times).
- Extra fields in `fields` (no matching `{{FieldName}}` in the template) are silently ignored; `GetPlaceholders` is the source of truth.
- All text replacement is exact string match (no regex on field names in the merge step).
- `GetPlaceholders` called on the template and `GetPlaceholders` called on a generated output file should return an empty set (all placeholders replaced).

### 4.3 `generate_confirmation_letters` tool (terminal, `Core/LetterGeneration`)

Registered alongside `execute_ledger_query` and `find_fuzzy_matches`. Described to the model:

```jsonc
// Tool: generate_confirmation_letters
// Generates one confirmation letter .docx per account entry. Terminal — calling this
// ends the run. Use only after execute_ledger_query has returned the filtered accounts.
{
  "template_file_id": "uuid",      // id from source_files (kind=template)
  "letter_date": "2026-06-21",     // ISO date (YYYY-MM-DD); used to populate LetterDate-style fields
  "accounts": [                     // non-empty list; one .docx generated per entry
    {
      "merge_fields": {             // key = PascalCase placeholder name from template
        "AccountName":  "Acme Corp",
        "AccountRef":   "AR-001",
        "Balance":      "$25,000.00",
        "Address":      "123 Main St, New York NY 10001",
        "ContactName":  "John Smith",
        "LetterDate":   "June 21, 2026",
        "AuditFirmName": "Smith & Partners LLP",
        "ConfirmationDeadline": "July 5, 2026"
      }
    }
  ]
}
```

**Tool returns** (to the LLM, and terminates the run):
```jsonc
{
  "generated_count":  5,
  "skipped_count":    0,
  "output_folder":    "M:\\Audits\\ClientX\\letters\\output",
  "documents": [
    {
      "doc_id":       "uuid",
      "account_name": "Acme Corp",
      "output_path":  "M:\\Audits\\ClientX\\letters\\output\\AR-001_AcmeCorp_2026-06-21.docx"
    }
  ]
}
```

**Validation (backend, before any file is written):**
1. `template_file_id` must exist in `source_files` with `kind = "template"` — else `VALIDATION` error back to the model (rail R4).
2. `accounts` must be non-empty — else `VALIDATION`.
3. `letter_date` must parse as a valid ISO date string — else `VALIDATION`.
4. For each account's `merge_fields`: every placeholder in the template's `schema_json` must be present — any missing field is a `VALIDATION` error returned per-account; the run does **not** partially generate.
5. Output folder must canonicalize to inside the engagement root — else `VALIDATION`.
6. Validation failures → re-prompt the model with the validation error list (rail R4, same cap of 2 re-prompts before `HaltedMalformedOutput`).

**Termination:** when this tool call succeeds, `AgentRunner` exits the loop with `RunStatus.DocumentsGenerated` (a new terminal state). No further LLM turns are issued. The `DocumentGenerationResult` is passed to the `documentsGenerated` SignalR event.

**Skipped accounts:** if a file cannot be written (disk full, path conflict that persists after overwrite attempt) the account is added to `skipped` with the error reason; generation continues for remaining accounts. A partial run (skipped > 0) still terminates with `DocumentsGenerated` but the `documentsGenerated` event payload includes the skip list and its reasons.

### 4.4 `DocumentGenerator` (`Infrastructure/Letters/DocumentGenerator.cs`)

Orchestrates the per-account generation loop. Called by `GenerateConfirmationLettersTool` after validation.

```csharp
public sealed class DocumentGenerator
{
    // Called once per run after tool validation passes.
    public async Task<DocumentGenerationResult> GenerateAllAsync(
        string templatePath,
        IReadOnlyList<LetterAccount> accounts,
        string outputFolder,
        string runId,
        string userId,
        IProgress<string> progress,   // emits runStatus narration per account
        CancellationToken ct)
    {
        Directory.CreateDirectory(outputFolder);   // idempotent
        var generated = new List<GeneratedDocument>();
        var skipped   = new List<(string AccountName, string Reason)>();

        foreach (var (account, seq) in accounts.Select((a, i) => (a, i + 1)))
        {
            ct.ThrowIfCancellationRequested();
            var accountName = account.MergeFields.GetValueOrDefault("AccountName", $"Account_{seq}");
            progress.Report($"Generating letter {seq}/{accounts.Count} — {accountName}…");

            var outputPath = BuildOutputPath(outputFolder, account, seq);
            try
            {
                _engine.Generate(templatePath, account.MergeFields, outputPath);
                var fileHash = _hasher.ComputeFileHash(outputPath);   // SHA-256 hex

                var doc = new GeneratedDocument {
                    Id           = Guid.NewGuid().ToString(),
                    RunId        = runId,
                    Seq          = seq,
                    AccountName  = accountName,
                    Balance      = account.MergeFields.GetValueOrDefault("Balance", ""),
                    TemplateHash = _hasher.ComputeFileHash(templatePath),
                    OutputPath   = outputPath,
                    FileHash     = fileHash,
                    GeneratedAt  = DateTimeOffset.UtcNow,
                    MergeFieldsJson = JsonSerializer.Serialize(account.MergeFields)
                };

                await _store.AppendAsync(doc, ct);        // writes to generated_documents + audit log
                generated.Add(doc);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                skipped.Add((accountName, ex.Message));
            }
        }

        return new DocumentGenerationResult(generated, skipped, outputFolder);
    }

    private static string BuildOutputPath(string folder, LetterAccount account, int seq)
    {
        // Sanitize: replace [^a-zA-Z0-9_-] with _ ; truncate each component to 80 chars.
        var accountRef  = Sanitize(account.MergeFields.GetValueOrDefault("AccountRef",  $"acct{seq}"));
        var accountName = Sanitize(account.MergeFields.GetValueOrDefault("AccountName", $"account{seq}"));
        var date        = Sanitize(account.MergeFields.GetValueOrDefault("LetterDate",  DateTimeOffset.UtcNow.ToString("yyyy-MM-dd")));
        return Path.Combine(folder, $"{accountRef}_{accountName}_{date}.docx");
    }
}
```

**Output path canonicalization:** `BuildOutputPath` result is `Path.GetFullPath`-ed and checked against the engagement root before any write (same check as `SqlGuard` path validation — failure throws `UnauthorizedAccessException` immediately).

**Template hash:** computed once before the loop and cached; if the template changes mid-run (file watcher fires) the hash is still the at-call-time hash — stored per document for auditability.

### 4.5 `GeneratedDocumentStore` + `document_generated` audit entry

**DB migration v2** (applied after Phase 2 migration v1, via `MigrationRunner`):

```sql
-- Migration version 2
CREATE TABLE IF NOT EXISTS generated_documents (
  id               TEXT PRIMARY KEY,    -- UUID v4
  run_id           TEXT NOT NULL,
  seq              INTEGER NOT NULL,    -- 1-based order within the run
  account_name     TEXT NOT NULL,
  balance          TEXT NOT NULL,       -- exact string from merge fields
  template_file_id TEXT,               -- FK to source_files.id (may be null if file removed)
  template_hash    TEXT NOT NULL,       -- SHA-256 hex of template at generation time
  output_path      TEXT NOT NULL,       -- canonical full path
  file_hash        TEXT NOT NULL,       -- SHA-256 of generated .docx
  generated_at     TEXT NOT NULL,       -- ISO-8601 UTC
  merge_fields_json TEXT               -- full {FieldName: value} map for auditability
);

-- Append-only protection (same pattern as audit_log):
CREATE TRIGGER IF NOT EXISTS no_update_generated_documents
  BEFORE UPDATE ON generated_documents BEGIN
    SELECT RAISE(ABORT, 'generated_documents is append-only'); END;
CREATE TRIGGER IF NOT EXISTS no_delete_generated_documents
  BEFORE DELETE ON generated_documents BEGIN
    SELECT RAISE(ABORT, 'generated_documents is append-only'); END;
```

**`document_generated` audit log entry** — new `entry_type` in the existing `audit_log` table, participates in the hash chain exactly like `proposal_emitted` and `run_tie_out`:

```csharp
// Appended once per generated document, in the same transaction as the generated_documents insert.
new AuditEntry {
    EntryType        = "document_generated",
    RunId            = runId,
    UserId           = userId,
    Action           = "generate_docx",
    TargetJson       = JsonSerializer.Serialize(new { output_path = doc.OutputPath }),
    ReasoningJson    = $"Account: {doc.AccountName}; Balance: {doc.Balance}",
    CitationsJson    = JsonSerializer.Serialize(new {
        template_path  = templatePath,
        template_hash  = doc.TemplateHash,
        merge_fields   = doc.MergeFieldsJson
    }),
    NewValue         = doc.FileHash,      // SHA-256 of the generated file
    ModelUsed        = modelUsed,
    Status           = "generated",
}
```

**`GeneratedDocumentStore.AppendAsync`** writes both rows atomically (SQLite transaction). `VerifyChain()` remains unchanged — it verifies the full chain including `document_generated` entries.

**`GetByRunId(runId)`** — reads from `generated_documents` (not audit_log) for efficient listing, returning `GeneratedDocument[]` ordered by `seq`.

### 4.6 New API endpoints

**`GET /api/letters/documents?run_id={runId}`** — list generated documents for a run (or all documents if `run_id` omitted, ordered by `generated_at` desc).

```jsonc
// 200
{ "documents": [
    {
      "id":           "uuid",
      "run_id":       "uuid",
      "seq":          1,
      "account_name": "Acme Corp",
      "balance":      "$25,000.00",
      "output_path":  "M:\\Audits\\ClientX\\letters\\output\\AR-001_AcmeCorp_2026-06-21.docx",
      "file_hash":    "sha256hex",
      "generated_at": "2026-06-21T09:14:22Z"
    }
  ]
}
// 404 if run_id provided but not found
```

**`GET /api/letters/documents/{docId}/content`** — returns the raw `.docx` bytes with `Content-Type: application/vnd.openxmlformats-officedocument.wordprocessingml.document` and `Content-Disposition: attachment; filename="..."`. Returns 404 if `docId` unknown or the file no longer exists on disk (deleted by the user). This is the "preview" path for Phase 3 — the add-in can request this to show the file size/hash but not render it in-pane (no `.docx` renderer in WebView2 add-in context).

**New SignalR events (server → client):**

| Event | Payload | When |
|---|---|---|
| `documentsGenerated` | `{ runId, generatedCount, skippedCount, outputFolder, documents: [{docId, accountName, balance, outputPath}], skipped: [{accountName, reason}] }` | `generate_confirmation_letters` tool call completes |

**Existing event reused:** `runStatus` emits per-account narration (`"Generating letter 1/5 — Acme Corp…"`) during generation, using the existing SignalR mechanism.

### 4.7 Add-in changes

**`LetterGenerationCard` component** — appears in the `ProposalList` area after a run returns `DocumentsGenerated` (like `TieOutCard` appears after tie-out):

```
┌─────────────────────────────────────────────────────┐
│  Confirmation Letters — Generated                   │
│                                                     │
│  5 letters generated  ·  0 skipped                  │
│  Output: M:\Audits\ClientX\letters\output\          │
│  [Copy folder path]                                 │
│                                                     │
│  ● Acme Corp          $25,000.00  [Copy path]       │
│  ● Delta Ltd          $42,000.00  [Copy path]       │
│  ● Theta Global       $31,250.00  [Copy path]       │
│  ● Zeta Corp          $18,500.00  [Copy path]       │
│  ● Beta Industries     $8,500.00  [Copy path]       │
│                                                     │
│  ⚠ Skipped: 0                                       │
└─────────────────────────────────────────────────────┘
```

- **"Copy path"** uses the Clipboard API (`navigator.clipboard.writeText(outputPath)`) — available in WebView2.
- **"Copy folder path"** copies the `output_folder` path.
- No "open in Explorer" in Phase 3 add-in context (WebView2 sandbox has no `shell.openExternal()` — this is a Phase 6 hub feature).
- Shows the SHA-256 file hash on hover (title tooltip) for auditability.

**`GeneratedDocumentList` component** — a persistent panel below `TieOutCard` that lists all documents from the current session (across multiple generation runs). Populated from `GET /api/letters/documents` on mount, and appended to via `documentsGenerated` events:

```
┌──────────────────────────────────────────────────────┐
│  Generated Letters                    [clear ▾]      │
│  ─────────────────────────────────────────────────   │
│  2026-06-21  Run 1                                   │
│    AR-001_AcmeCorp_2026-06-21.docx      [Copy path]  │
│    AR-004_DeltaLtd_2026-06-21.docx      [Copy path]  │
│    AR-008_ThetaGlobal_2026-06-21.docx   [Copy path]  │
│    ...                                               │
└──────────────────────────────────────────────────────┘
```

This panel is hidden until at least one `documentsGenerated` event has fired in the session (or `GET /api/letters/documents` returns at least one row).

**`RunStatus.DocumentsGenerated`** terminal state handling in the Zustand store: when `runCompleted { terminalState: "DocumentsGenerated" }` fires, the store clears any pending `ProposalList` and shows `LetterGenerationCard` with the result from the `documentsGenerated` payload (which fires at the same time).

### 4.8 System prompt v3 (`Core/Prompts/agent-system-v3.md`)

Phase 3 system prompt extends Phase 2's with these additions (content-hashed into audit log entries, same as Phase 2):

**Template-aware registered-file block** (already covered by §4.1 — the registered-file summary builder now renders templates differently from structured files):
```
{{registeredFilesSummary}}
    (includes template placeholder list alongside structured file column schemas)
```

**AR/AP aging query instructions:**
```
To query an AR or AP aging file, use execute_ledger_query with read_csv_auto or
read_xlsx on the registered file path. Apply normalize_amount() on the balance column.
Filter accounts above the configured materiality threshold:
  WHERE normalize_amount(CAST(balance_column AS VARCHAR)) > {{materialityThreshold}}
Order by balance DESC so the largest balances appear first in your summary.
```

**Letter generation instructions:**
```
After querying the aging file and identifying accounts above materiality, call
generate_confirmation_letters with:
  - template_file_id: the id of the registered template file (kind=template)
  - letter_date: today's date in YYYY-MM-DD format
  - accounts[]: one entry per qualifying account; merge_fields must contain
    every placeholder listed in the template's "Required merge fields"
    (shown in the registered-file summary above)

The LetterDate merge field should be formatted as a human-readable date (e.g. "June 21, 2026"),
not ISO format, unless the template design specifies otherwise.

Never emit cell-change proposals for letter generation — use generate_confirmation_letters only.
generate_confirmation_letters terminates the run; do not call any other tool after it.
```

**Materiality note:**
```
If no materiality threshold is configured (shown as "unconfigured" in the prompt context),
ask the user to specify the threshold before proceeding with generation. Do not assume
a default materiality for letter generation.
```

All Phase 1 + Phase 2 instructions unchanged: never compute, cite-or-refuse, emit via tool only.

### 4.9 Configuration additions (Phase 3)

| Key | Default | Notes |
|---|---|---|
| `Letters:OutputFolder` | `{EngagementRoot}/letters/output` | D34 — created on first use; must be inside engagement root |
| `Letters:MaxAccountsPerRun` | `200` | Guard against oversized batches; validation error if `accounts[]` exceeds this |

Config validation-on-start (same pattern as `ReconciliationOptions`):
- `Letters:MaxAccountsPerRun` must be 1–1000 — else fatal with named key.
- `Letters:OutputFolder` if explicitly configured: `Path.GetFullPath` must be inside `Engagement:RootPath` — else fatal.

**`MaterialityThreshold` re-use:** Phase 3 reads `Reconciliation:MaterialityThreshold` (Phase 2 config key). The system prompt v3 receives the materiality value (or "unconfigured") for injection into the aging query instruction at run time.

---

## 5. Golden dataset (fixtures — built before the agent, used by everything)

`tests/fixtures/golden/confirmation_letters/`:

**`ar_aging.csv`** — 8 accounts, `date, account_ref, account_name, balance, address, contact_name, contact_email, days_outstanding`. Balance values DECIMAL-exact; one account uses `(950.00)` parentheses-negative (credit balance — should parse as negative, excluded by the `> materiality` filter). Values:

| AccountRef | AccountName | Balance (raw) | Above $5,000? |
|---|---|---|---|
| AR-001 | Acme Corp | `25000.00` | ✅ |
| AR-002 | Beta Industries | `8500.00` | ✅ |
| AR-003 | Gamma Partners | `950.00` | ❌ |
| AR-004 | Delta Ltd | `42000.00` | ✅ |
| AR-005 | Epsilon LLC | `3200.00` | ❌ |
| AR-006 | Zeta Corp | `18500.00` | ✅ |
| AR-007 | Eta Services | `(950.00)` | ❌ (credit balance, negative) |
| AR-008 | Theta Global | `31250.00` | ✅ |

**`letter_template.docx`** — a minimal valid `.docx` with eight `{{FieldName}}` placeholders deliberately spread across merge runs (to exercise the run-consolidation path). Required fields:
```
{{AccountName}}, {{AccountRef}}, {{Balance}}, {{Address}},
{{ContactName}}, {{LetterDate}}, {{AuditFirmName}}, {{ConfirmationDeadline}}
```
Body text (simplified): _"Dear {{ContactName}}, We are engaged as auditors of [client]. Please confirm the balance of {{Balance}} as of [date]. — {{AuditFirmName}}"_

At least one placeholder (`{{AccountName}}`) must be split across two `<w:r>` runs in the raw XML (introduced deliberately during template authoring) to validate the run-consolidation path.

**`expected_merge_fields.json`** — per-account expected merge-field map for the 5 qualifying accounts, including `AuditFirmName: "Test Audit Firm LLP"` and `ConfirmationDeadline: "July 5, 2026"`:
```jsonc
[
  { "AccountRef": "AR-001", "AccountName": "Acme Corp",   "Balance": "$25,000.00", ... },
  { "AccountRef": "AR-002", "AccountName": "Beta Industries", ... },
  { "AccountRef": "AR-004", "AccountName": "Delta Ltd",   ... },
  { "AccountRef": "AR-006", "AccountName": "Zeta Corp",   ... },
  { "AccountRef": "AR-008", "AccountName": "Theta Global", ... }
]
```

**`expected_above_materiality.json`** — the 5 account refs expected above $5,000 materiality, for the golden-math test.

`make-golden-workbook` tool extended to also: copy `ar_aging.csv` into `demo.xlsx` as a second sheet ("ArAging"), and write `letter_template.docx` from a programmatically-built minimal OpenXML document (so the fixture is repo-reproducible without checking in a binary template, or alternatively the `.docx` is committed as a tracked binary — decide in-task, note in ADR-003).

---

## 6. Test plan (write alongside the code — §17, §13 Phase 3)

| Suite | Cases (minimum) |
|---|---|
| **TemplateEngine** (Core.Tests) | `GetPlaceholders`: returns all 8 field names from fixture template; empty template → empty set; template with no `{{...}}` → empty set; placeholder split across runs → correctly detected after consolidation. `Generate`: all fields provided → output file contains no `{{...}}` tokens; missing required field → `TemplateValidationException` with field list; extra field → silently ignored; run-consolidation: template with split `{{AccountName}}` → correctly replaced in output; source template unmodified after `Generate`; overwrite: existing file at outputPath replaced cleanly; output file opened by OpenXML SDK → valid `.docx` (no corruption); determinism: same inputs → byte-identical output |
| **DocumentGenerator + GeneratedDocumentStore** (Infra.Tests) | golden-letter test: run against `ar_aging.csv` + `letter_template.docx` with mock agent supplying the 5 above-threshold accounts → 5 files written to temp output folder → read each back with `TemplateEngine.GetPlaceholders` → empty (all fields replaced); `generated_documents` rows = 5, `seq` 1–5, `file_hash` non-null; 5 `document_generated` audit entries appended → `VerifyChain()` true; determinism: re-running with same merge fields → identical `file_hash`; `GeneratedDocumentStore` append-only trigger: UPDATE → ABORT; DELETE → ABORT; skip on write failure: one account's target path is read-only → that account skipped; other 4 generated; output path outside engagement root → `UnauthorizedAccessException` before any file written |
| **generate_confirmation_letters validation** (Core.Tests, mocked `ILlmGateway`) | valid call → `RunStatus.DocumentsGenerated`; missing required merge field → `VALIDATION` re-prompt (R4); missing template_file_id → `VALIDATION`; empty accounts → `VALIDATION`; invalid letter_date → `VALIDATION`; accounts > `MaxAccountsPerRun` → `VALIDATION`; `skipped` populated when a file write fails; R4 cap: 2 re-prompts then `HaltedMalformedOutput`; `documentsGenerated` SignalR event fires exactly once after successful tool call; `document_generated` audit entries participate in hash chain |
| **AR aging materiality filter** (Infra.Tests) | `execute_ledger_query` against `ar_aging.csv` with `normalize_amount` + `WHERE > 5000` → exactly 5 rows returned (AR-001/002/004/006/008); `(950.00)` parses as -950 → excluded; `950.00` → excluded; ordering by balance DESC verified against fixture |
| **API** (Backend.Tests) | `GET /api/letters/documents` with valid run_id → 5 documents ordered by seq; `GET /api/letters/documents` without run_id → all documents; `GET /api/letters/documents/{docId}/content` → 200 + `application/vnd...` + filename header; unknown docId → 404; missing file on disk → 404 (not 500); all routes require session token (401 without); `GET /api/letters/documents?run_id=unknown` → 404; LettersController does not hold run-lock |
| **Add-in** (jest, mocked fetch + SignalR) | `LetterGenerationCard`: renders 5 accounts with copy-path buttons; "0 skipped" variant; skipped account list shown when skippedCount > 0; `documentsGenerated` event → card appears; copy-path button calls `navigator.clipboard.writeText` with full path. `GeneratedDocumentList`: hidden when no documents; `documentsGenerated` appends to list without re-fetch; run-grouped display (2 runs → 2 groups); `GET /api/letters/documents` called on mount (documents from previous sessions shown). `RunStatus.DocumentsGenerated` clears `ProposalList` and shows `LetterGenerationCard` |
| **E2E — letter generation** (manual, checklisted) | §0 demo on Windows desktop Excel; results in `specs/PHASE_3_E2E_RESULTS.md` |
| **E2E — Mac** (manual) | same checklist on Mac desktop Excel |

CI: `dotnet test` + `npm test` green required; golden-letter test drift (unexpected file content) fails the build. All Phase 1 + Phase 2 test suites must remain green — a regression blocks Phase 3 merge.

---

## 7. Task list

> **Conventions:** ID `T-3xx`; **Size** S ≈ ≤1 day, M ≈ 2–4 days; **Deps** = must be complete.
> Phase 2 IDs referenced as `P2:T-2xx`. Acceptance = the task is done when that statement is
> demonstrably true. Order within a workstream is execution order. Workstreams B/C/D run in
> parallel after A is complete.

### Workstream A — Scaffolding & fixtures

- [ ] **T-301 · S · deps: P2:T-245** Golden fixture extensions per §5: `ar_aging.csv` (8 accounts, exact balances, one parentheses-negative); `letter_template.docx` (8 merge fields, one placeholder deliberately split across runs in raw XML); `expected_merge_fields.json`; `expected_above_materiality.json`. Extend `make-golden-workbook` to copy `ar_aging.csv` as an Excel sheet and write `letter_template.docx` programmatically.
  *Acceptance:* `make-golden-workbook` regenerates `letter_template.docx`; `TemplateEngine.GetPlaceholders` on it returns exactly 8 names; the split-placeholder is confirmed split in raw XML (`ooxml.exe` or PowerShell inspection); all fixture files committed.

- [ ] **T-302 · S · deps: P2:T-202** DB migration v2: `generated_documents` table + two append-only triggers per §4.5; applied by `MigrationRunner` on startup after v1; idempotent.
  *Acceptance:* startup creates the table + triggers if absent; running v2 migration twice → no error; UPDATE/DELETE on `generated_documents` → SQLite ABORT.

- [ ] **T-303 · S · deps: P2:T-104** Config additions per §4.9: `LettersOptions` typed class; validation-on-start (`MaxAccountsPerRun` 1–1000; explicit `OutputFolder` inside root); defaults wired.
  *Acceptance:* `Letters:MaxAccountsPerRun = 0` → fatal with named key; `Letters:OutputFolder` pointing outside `EngagementRoot` → fatal; default `OutputFolder` derived from `EngagementRoot` with no crash.

### Workstream B — Document generation engine

- [ ] **T-311 · M · deps: T-301** `TemplateEngine` per §4.2: `GetPlaceholders` (regex scan of consolidated body text), `Generate` (copy → open → consolidate runs → replace → save), `ConsolidateRuns` helper, `AllTextParts` (body + headers + footers), `TemplateValidationException`.
  *Acceptance:* TemplateEngine suite (§6) green: all placeholder cases, split-placeholder detection, missing-field exception, extra-field silence, source-template unmodified, output-valid-docx, determinism, overwrite.

- [ ] **T-312 · M · deps: T-311, T-302** `DocumentGenerator` per §4.4: per-account loop, output path builder + canonicalization check, `GeneratedDocumentStore.AppendAsync` wired in, progress narration via `IProgress<string>`, skip-on-write-failure path.
  *Acceptance:* DocumentGenerator + GeneratedDocumentStore suite (§6) green: golden-letter test (5 files generated, placeholders all replaced, `file_hash` stable across identical inputs); skip test; path-outside-root test; audit-chain integrity after generation.

- [ ] **T-313 · M · deps: T-312, P2:T-124** `GenerateConfirmationLettersTool` per §4.3 registered in `AgentRunner`: validation (template_file_id kind check, non-empty accounts, letter_date parse, merge-field completeness, accounts-cap), call `DocumentGenerator.GenerateAllAsync`, return `DocumentGenerationResult`, terminal with `RunStatus.DocumentsGenerated`; `documentsGenerated` SignalR event fired.
  *Acceptance:* mocked-LLM agent-loop tests (§6) green: happy path → `DocumentsGenerated` terminal state + event; all 5 validation failure cases → re-prompt (R4); R4 cap fires; run-lock released on `DocumentsGenerated`; `document_generated` audit entries in chain.

### Workstream C — Storage & API

- [ ] **T-321 · S · deps: T-302, P2:T-221** `GeneratedDocumentStore` per §4.5: `AppendAsync` (transaction over `generated_documents` insert + `audit_log` append), `GetByRunId`, `GetAll`; wire `document_generated` audit entry type in `AuditStore`.
  *Acceptance:* store suite (§6) green; `VerifyChain()` returns true after N mixed entry types (including `document_generated`); tamper a `document_generated` row → false.

- [ ] **T-322 · S · deps: T-321, P2:T-141** `LettersController` per §4.6: `GET /api/letters/documents` (with and without `run_id` query param), `GET /api/letters/documents/{docId}/content` (bytes, 404 on missing file); auth middleware unchanged; controller does not hold run-lock.
  *Acceptance:* API suite (§6) green: list, content download, 404 cases, 401 without token.

### Workstream D — Add-in UI

- [ ] **T-331 · M · deps: P2:T-233** `LetterGenerationCard` per §4.7: renders generated count, skipped count, output folder path, per-account list with copy-path buttons, skip list with reasons; `RunStatus.DocumentsGenerated` + `documentsGenerated` event wired in Zustand store.
  *Acceptance:* LetterGenerationCard jest tests (§6) green: happy path, skipped-count variant, copy-path clipboard call, `RunStatus.DocumentsGenerated` clears ProposalList.

- [ ] **T-332 · S · deps: T-331, T-322** `GeneratedDocumentList` per §4.7: fetches `GET /api/letters/documents` on mount; appended via `documentsGenerated` events; hidden until first document; run-grouped display.
  *Acceptance:* GeneratedDocumentList jest tests (§6) green: empty state (hidden), append-on-event (no re-fetch), two-run grouping, copy-path for each item.

### Workstream E — System prompt, integration, demo

- [ ] **T-341 · M · deps: T-313, P2:T-241** Phase 3 system prompt `agent-system-v3.md` per §4.8: aging-file query instructions, materiality-filter SQL pattern, merge-field mapping guidance, `generate_confirmation_letters` terminal-tool note, unconfigured-materiality instruction; `AgentRunner` selects v3 when letter tools are registered; registered-file summary builder updated to render `kind=template` with placeholder list.
  *Acceptance:* live smoke (real Gemini key + registered `ar_aging.csv` + `letter_template.docx`): agent writes correct `WHERE normalize_amount(...) > threshold` SQL; calls `generate_confirmation_letters` with all 8 required merge fields populated; prompt hash changes when the file changes.

- [ ] **T-342 · M · deps: T-312, T-332, T-341** Letter generation E2E (mocked LLM at gateway seam, real DuckDB + OpenXML + audit log + real Excel via `demo.xlsx`): §0 demo path — register `ar_aging.csv` + `letter_template.docx` → prompt → agent queries aging → calls `generate_confirmation_letters` with 5 accounts → 5 files written → `GeneratedDocumentList` shows 5 rows → `VerifyChain()` true; determinism re-run.
  *Acceptance:* E2E checklist created at `specs/PHASE_3_E2E_RESULTS.md`; checklist passes on Windows desktop Excel.

- [ ] **T-343 · S · deps: T-342** Same E2E on **Mac desktop Excel**.
  *Acceptance:* checklist passes on Mac; any deviations from Windows filed as issues with `phase-3` + `mac` labels.

- [ ] **T-344 · S · deps: T-342** Live-provider demo rehearsal: real Gemini key, registered aging + template, "Generate confirmation letters for all AR accounts above materiality" → 5 `.docx` files, correct content, chain verified. Tune v3 prompt if merge fields are wrong or incomplete.
  *Acceptance:* demo runs end-to-end live 3× consecutively with 5 well-formed letters.

- [ ] **T-345 · S · deps: T-344** Phase 3 close-out: README section ("registering a template, generating confirmation letters, reviewing outputs"); ADR-003 (template engine approach, run consolidation strategy, fixture .docx binary vs programmatic, output-path sanitization); update `TECHNICAL_DESIGN.md` §13 Phase 3 checkboxes; Phase 4 (RAG) contract notes.
  *Acceptance:* a new developer can reproduce the §0 demo from README alone; `PHASE_3_E2E_RESULTS.md` committed with sign-off; all Phase 3 checkboxes ticked.

### Dependency graph (summary)

```
A: T-301, T-302, T-303   (independent — run in parallel)

B: T-311(T-301)
   T-312(T-311, T-302)
   T-313(T-312, P2:T-124)

C: T-321(T-302, P2:T-221)
   T-322(T-321, P2:T-141)

D: T-331(P2:T-233)
   T-332(T-331, T-322)

E: T-341(T-313, P2:T-241)
   T-342(T-312, T-332, T-341)
   T-343(T-342)
   T-344(T-342)
   T-345(T-344)
```

Critical path: **T-302 → T-312 → T-313 → T-341 → T-342 → T-344 → T-345**
Parallel fast path: **T-311 → T-312** (can race against scaffolding); **T-321 → T-322** (can race against B)

---

## 8. Definition of done (Phase 3 gate)

1. §0 demo passes live on Windows **and** Mac desktop Excel (T-342/T-343/T-344): 5 correct, openable `.docx` files generated from the golden fixtures.
2. All automated suites in §6 are green in CI with the LLM mocked; golden-letter determinism check (same merge fields → identical `file_hash`) fails the build on drift.
3. All Phase 1 + Phase 2 test suites remain green — no regression (required CI check).
4. `TemplateEngine` generates a valid, openable `.docx` (not corrupted by the run-consolidation pass); validated by opening the golden output with the OpenXML SDK and confirming zero `document_generated` placeholders remain.
5. A template whose placeholder is split across Word runs is correctly detected by `GetPlaceholders` and correctly replaced by `Generate` (asserted by the split-placeholder fixture).
6. Five `document_generated` audit entries are appended (one per letter); `VerifyChain()` passes; tampering a `document_generated` row breaks the chain (asserted by tamper test).
7. `generated_documents` table rows match the audit entries (same `file_hash`, `generated_at`, `account_name`); UPDATE/DELETE blocked by triggers.
8. Accounts below materiality do not appear in the generation result (asserted by the golden-math test: exactly 5 out of 8 accounts; the parentheses-negative credit-balance account is excluded).
9. Output paths are inside the engagement root; an attempted path-traversal by the model is caught before any write (asserted by path-canonicalization test).
10. `LetterGenerationCard` shows generated count, per-account list, and copy-path clipboard action; `GeneratedDocumentList` persists across prompts (documents from earlier runs in the same session remain visible).
11. All new `/api/letters/*` routes require the session token; `LettersController` does not hold the run-lock.
12. Close-out (T-345) merged: README, ADR-003, design-doc checkboxes, Phase 4 (RAG) contract notes.

---

## 9. Risks specific to Phase 3 execution

| Risk | Watch-for / fallback |
|---|---|
| **Word run fragmentation deeper than adjacent same-rPr runs** — Word may split `{{Acc` and `ountName}}` in a single run with different rPr (e.g. partial spellcheck markup) | Add a second-pass "paragraph text concatenation" fallback: if `GetPlaceholders` finds zero fields but the raw concatenated paragraph text contains `{{`, fall back to paragraph-level replacement (replace within the concatenated string, rebuild a single run). Note in ADR-003 |
| **`DocumentFormat.OpenXml` NuGet version pinning** — breaking API changes between 2.x and 3.x | Pin to `DocumentFormat.OpenXml` 3.x in `Infrastructure.csproj`; note exact version in ADR-003; the lock file keeps CI deterministic |
| **`letter_template.docx` committed as binary** — git diffs unreadable; also requires the split-placeholder to be manually crafted | Programmatic generation in `make-golden-workbook` is preferred (fully reproducible); binary commit is the fallback if OpenXML construction of a split run proves fiddly. Decide in T-301, record in ADR-003 |
| **Large batch generation time** — 50+ accounts at 200ms/letter = 10+ seconds; `runStatus` narration fills the pane | Phase 3 cap is `Letters:MaxAccountsPerRun = 200` + tool validation; per-account `runStatus` events keep the UI responsive; if > 30 accounts becomes common, consider async streaming in a post-Phase-3 iteration |
| **Output folder path on Mac vs Windows** — `{EngagementRoot}/letters/output` vs `{EngagementRoot}\letters\output` | `Path.Combine` is already platform-aware; `Path.GetFullPath` canonicalization and `Path.DirectorySeparatorChar` suffix check (from `SqlGuard`) apply unchanged; E2E on Mac (T-343) is the proof |
| **Materiality unconfigured in the demo** — agent asks back for a threshold, demo stalls | `Reconciliation:MaterialityThreshold` required in the demo pre-conditions; make-golden-workbook README notes this; v3 prompt instructs agent to ask, not guess |
| **Determinism of `.docx` output across OpenXML SDK versions** — a patch update could change internal XML ordering or timestamp fields | Determinism check compares `file_hash`; if OpenXML SDK patch version changes the hash, pin the version and note in ADR-003; the test asserts same inputs → same hash within the same build |
| **Phase 1 + Phase 2 test regressions from new `RunStatus` enum value or audit entry type** — mocked test scripts may hard-code `ProposalsReady` as the only terminal state | The mocked-LLM agent-loop tests in Phase 1/2 already check specific terminal states; add `DocumentsGenerated` as an expected terminal state in Phase 3 loop tests, without modifying Phase 1/2 tests (which explicitly assert `ProposalsReady` / `HaltedStepLimit` etc.) |

---

## 10. Contract notes for Phase 4 (RAG) to reuse

- **Source-file registry (`SourceFileRegistry`)** — Phase 4 registers PDF contracts and IFRS PDFs the same way (`POST /api/files`); add `kind = "document"` to the enum. The `schema_json` field for documents will hold metadata from the parsing step (page count, detected language) rather than column types or placeholder names.
- **Versioned migrations (`MigrationRunner`)** — Phase 4 adds a `document_chunks` table as migration v3 (SQLite + vector extension rows); and an `embedding_jobs` table as migration v4 (async indexing queue). Never edit shipped migrations v1/v2/v3.
- **Audit log** — Phase 4 appends `document_indexed` entry type (file_id, chunk_count, model_used for embedding, content_hash); participates in the existing hash chain.
- **`TemplateEngine.GetPlaceholders` pattern** — Phase 4's `ChunkExtractor` follows the same "inspect before use" pattern: scan the file to learn its structure before building embeddings.
- **`SqlGuard`** — Phase 4 does not extend `SqlGuard` (RAG retrieval does not use DuckDB SQL for unstructured data); the vector search path bypasses `SqlGuard` entirely and operates on the SQLite+vec index only.
- **Config validation-on-start** — Phase 4 adds `Rag:EmbeddingModelPath` (required if RAG is used) and `Rag:ChunkSize` / `Rag:ChunkOverlap`; same pattern as `LettersOptions`.
