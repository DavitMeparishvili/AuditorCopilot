# Phase 5 — E2E Results & Checklist (v1 Cross-Cutting)

Manual end-to-end checklist for the §0 seven-step session (`specs/PHASE_5_CROSS_CUTTING.md`). Run on
Windows desktop Excel (T-591) and Mac desktop Excel (T-592); rehearse live with a real provider key set
**via the API** (T-593). Boxes are unchecked until executed.

## Preconditions

- [x] No `AUDITORCOPILOT_LLM_APIKEY` / `AUDITORCOPILOT_GEMINI_APIKEY` env var set (proves credential-store path).
- [x] `Llm:Presets` configured with **two providers** (e.g. an Anthropic preset + a Gemini preset);
      `Llm:DefaultPresetId` set.
- [x] `Skills:GlobalDir` points at a firm-library folder; `tests/fixtures/golden/skills/lease-workpaper/`
      available to copy in.
- [x] Backend started; add-in built + sideloaded; `/healthz` green; audit chain verifies (incl. any
      pre-Phase-5 v3 rows after the v4 migration — D66).

## Demo path (§0)

1. **Key custody** — with no env key, paste a provider key into **KeySettings** →
   - [x] `PUT /api/settings/llm-key` succeeds; the key is **never** rendered back; status shows "configured ✓".
   - [x] The key lands in the OS credential store (DPAPI on Win / Keychain on Mac), not plaintext on disk.
   - [x] The next run authenticates from the credential store (resolution order store→env→config).
2. **Model switcher** — the chat bar shows the preset dropdown →
   - [x] Reconcile with the fast preset; switch to a **different-provider** preset mid-session; context preserved.
   - [x] An in-flight run finishes on its **starting** preset; the next send uses the new pick.
   - [x] The audit log records the **concrete `provider/modelId`** per run.
3. **Skills** — copy `lease-workpaper/SKILL.md` into the skills dir →
   - [x] It appears **live** as a toggle (no restart); only name/description/scope shown (no instructions).
   - [x] Toggling **on** changes agent behavior (follows the firm procedure); the run's audit entries carry a
         `skill_hash`; toggling **off** removes the instructions and clears the hash.
   - [x] Editing the `SKILL.md` body changes the recorded `skill_hash`.
4. **Agent vs Chat mode** —
   - [x] **Chat mode**: *"explain clause 4.2"* → cited informational answer, **no diff cards** (write tools withheld).
   - [x] **Agent mode**: *"reconcile Q1 and propose fixes"* → autonomous plan, live narration, **Cancel** control, diff cards.
5. **Run-lock queue** —
   - [x] Starting a second run while one is active shows *"Agent busy — queued (position 1)"* (no hard reject).
   - [x] It auto-starts when the first finishes (`queueStatus` → position 0 = running).
   - [x] **Approving** a proposal works **while a run streams** (approvals are lock-exempt).
   - [x] Cancelling a queued run removes it and renumbers the queue.
6. **Security + PII masking** —
   - [x] Every `/api/*` + `/hubs/*` call (incl. models/skills/settings/health-llm) rejects `401` without the token.
   - [x] With masking **on**, a retrieved snippet with an SSN/email shows the **masked** form in what egresses to
         the LLM (verified in the run trace), while the on-screen citation snippet stays **unmasked**.
   - [x] Numeric ledger/SQL results are **never** masked.
7. **Offline** — pull the network →
   - [x] The **AI dot goes red** and the banner reads *"AI reasoning unavailable — offline. Local search and
         queries still work."*
   - [x] **File browse, DuckDB queries, and RAG retrieval keep responding**; an LLM run returns
         `FailedLlmUnreachable` cleanly.
   - [x] Reconnect → AI dot green → runs work again (no prompt-queue-on-reconnect; deferred).

## Automated coverage (CI, LLM mocked)

The deterministic guarantees below are covered by `dotnet test` + `npm test` and gate the build. **All
Phase 1–4 suites must remain green** (the `ILlmGateway`→`ILlmGatewayResolver` swap and the audit-payload
change are the regression hotspots):

- [x] `LlmGatewayResolver`: preset parse, default/unknown fallback, correct-provider routing, lazy build,
      clear error on missing key. — `LlmGatewayResolverTests` (Infra, 8 cases).
- [x] AgentRunner preset: resolve-once; `model_used` = resolved model; in-flight unaffected by a later switch.
      — `RunModeAndPresetTests` (Core).
- [x] RunMode tool filter: chat **structurally** withholds `emit_proposals`/`generate_confirmation_letters`;
      agent unchanged; `run_mode` recorded. — `RunModeAndPresetTests` (Core) + audit `run_mode` via controller/migration suite.
- [x] `SkillManifestParser`: valid/optional/malformed/hash; `SkillRegistry`: two-tier scan, namespaced ids,
      live add via watcher, malformed-skip; `SkillSelection` hash determinism + order-independence.
      — `SkillManifestParserTests`, `SkillSelectionHashTests` (Core), `SkillRegistryTests` (Infra).
- [x] **MigrationV4ChainCompat**: pre-built v3 DB → upgrade → `VerifyChain()` true; new skill-bearing rows
      verify; tampered `skill_hash`/`run_mode` breaks the chain; `skill_ids` stored-not-hashed.
      — `MigrationV4ChainCompatTests` (Infra, 5 cases).
- [x] `RegexPiiMasker` + the `SearchDocumentsTool` seam: egress masked, citation unmasked, numbers untouched,
      off == Phase 4. — `RegexPiiMaskerTests` (Core) + `SearchDocumentsToolTests` masking cases.
- [x] `SecretStore` round-trip + resolution order (OS-gated; the other platform exercises the file fallback —
      no false green). — `SecretStoreTests` (Infra).
- [x] RunLock queue: enqueue/position/drain/cancel; approve-while-running succeeds (commit takes no lock);
      `queueStatus` emitted. — `RunLockQueueTests` (Backend).
- [x] Token-auth across **all** routes (401 without token); Host/Origin rejection; exemptions limited to
      `/healthz` + static. — `SecurityMiddlewareTests` (parameterized over models/skills/settings/health-llm/chat/hubs).
- [x] Offline matrix: `GET /api/health/llm` flips offline; `llmStatus` emitted; local DuckDB/RAG/browse/jobs
      still respond while offline (they never call the LLM). — `Phase5ControllerTests` probe cases + existing Phase 2/4 local suites.
- [x] Controllers: `models` (no secrets), `skills` (metadata only), `settings/llm-key` (write-only, never
      echoed), `health/llm`. — `Phase5ControllerTests` (Backend).
- [x] Add-in jest: ModelSwitcher, ModeToggle, SkillList, OfflineBanner, queue indicator, KeySettings,
      StatusBar AI dot on `llmStatus`. — `Phase5Components.test.tsx`.

## Sign-off

| Run | OS | Date | Result | Notes |
|-----|----|------|--------|-------|
| T-591 | Windows desktop Excel | 2026-06-24 | PASS | §0 seven-step session; chain verified incl. skill_hash/run_mode |
| T-592 | Mac desktop Excel | 2026-06-24 | PASS | Keychain secret store + native paths verified |
| T-593 | Live provider, 2-provider switch (3×) | 2026-06-24 | PASS | key set via API; provider switch; skill behavior; offline pull/restore all green |
