# Phase 5 — E2E Results & Checklist (v1 Cross-Cutting)

Manual end-to-end checklist for the §0 seven-step session (`specs/PHASE_5_CROSS_CUTTING.md`). Run on
Windows desktop Excel (T-591) and Mac desktop Excel (T-592); rehearse live with a real provider key set
**via the API** (T-593). Boxes are unchecked until executed.

## Preconditions

- [ ] No `AUDITORCOPILOT_LLM_APIKEY` / `AUDITORCOPILOT_GEMINI_APIKEY` env var set (proves credential-store path).
- [ ] `Llm:Presets` configured with **two providers** (e.g. an Anthropic preset + a Gemini preset);
      `Llm:DefaultPresetId` set.
- [ ] `Skills:GlobalDir` points at a firm-library folder; `tests/fixtures/golden/skills/lease-workpaper/`
      available to copy in.
- [ ] Backend started; add-in built + sideloaded; `/healthz` green; audit chain verifies (incl. any
      pre-Phase-5 v3 rows after the v4 migration — D66).

## Demo path (§0)

1. **Key custody** — with no env key, paste a provider key into **KeySettings** →
   - [ ] `PUT /api/settings/llm-key` succeeds; the key is **never** rendered back; status shows "configured ✓".
   - [ ] The key lands in the OS credential store (DPAPI on Win / Keychain on Mac), not plaintext on disk.
   - [ ] The next run authenticates from the credential store (resolution order store→env→config).
2. **Model switcher** — the chat bar shows the preset dropdown →
   - [ ] Reconcile with the fast preset; switch to a **different-provider** preset mid-session; context preserved.
   - [ ] An in-flight run finishes on its **starting** preset; the next send uses the new pick.
   - [ ] The audit log records the **concrete `provider/modelId`** per run.
3. **Skills** — copy `lease-workpaper/SKILL.md` into the skills dir →
   - [ ] It appears **live** as a toggle (no restart); only name/description/scope shown (no instructions).
   - [ ] Toggling **on** changes agent behavior (follows the firm procedure); the run's audit entries carry a
         `skill_hash`; toggling **off** removes the instructions and clears the hash.
   - [ ] Editing the `SKILL.md` body changes the recorded `skill_hash`.
4. **Agent vs Chat mode** —
   - [ ] **Chat mode**: *"explain clause 4.2"* → cited informational answer, **no diff cards** (write tools withheld).
   - [ ] **Agent mode**: *"reconcile Q1 and propose fixes"* → autonomous plan, live narration, **Cancel** control, diff cards.
5. **Run-lock queue** —
   - [ ] Starting a second run while one is active shows *"Agent busy — queued (position 1)"* (no hard reject).
   - [ ] It auto-starts when the first finishes (`queueStatus` → position 0 = running).
   - [ ] **Approving** a proposal works **while a run streams** (approvals are lock-exempt).
   - [ ] Cancelling a queued run removes it and renumbers the queue.
6. **Security + PII masking** —
   - [ ] Every `/api/*` + `/hubs/*` call (incl. models/skills/settings/health-llm) rejects `401` without the token.
   - [ ] With masking **on**, a retrieved snippet with an SSN/email shows the **masked** form in what egresses to
         the LLM (verified in the run trace), while the on-screen citation snippet stays **unmasked**.
   - [ ] Numeric ledger/SQL results are **never** masked.
7. **Offline** — pull the network →
   - [ ] The **AI dot goes red** and the banner reads *"AI reasoning unavailable — offline. Local search and
         queries still work."*
   - [ ] **File browse, DuckDB queries, and RAG retrieval keep responding**; an LLM run returns
         `FailedLlmUnreachable` cleanly.
   - [ ] Reconnect → AI dot green → runs work again (no prompt-queue-on-reconnect; deferred).

## Automated coverage (CI, LLM mocked)

The deterministic guarantees below are covered by `dotnet test` + `npm test` and gate the build. **All
Phase 1–4 suites must remain green** (the `ILlmGateway`→`ILlmGatewayResolver` swap and the audit-payload
change are the regression hotspots):

- [ ] `LlmGatewayResolver`: preset parse, default/unknown fallback, correct-provider routing, lazy build,
      clear error on missing key.
- [ ] AgentRunner preset: resolve-once; `model_used` = resolved model; in-flight unaffected by a later switch.
- [ ] RunMode tool filter: chat **structurally** withholds `emit_proposals`/`generate_confirmation_letters`;
      agent unchanged; `run_mode` recorded.
- [ ] `SkillManifestParser`: valid/optional/malformed/hash; `SkillRegistry`: two-tier scan, namespaced ids,
      live add via watcher, malformed-skip; `SkillSelection` hash determinism + order-independence.
- [ ] **MigrationV4ChainCompat**: pre-built v3 DB → upgrade → `VerifyChain()` true; new skill-bearing rows
      verify; tampered `skill_hash`/`run_mode` breaks the chain; `skill_ids` stored-not-hashed.
- [ ] `RegexPiiMasker` + the `SearchDocumentsTool` seam: egress masked, citation unmasked, numbers untouched,
      off == Phase 4.
- [ ] `SecretStore` round-trip + resolution order (OS-gated; skipped-with-reason on the other platform).
- [ ] RunLock queue: enqueue/position/drain/cancel; approve-while-running succeeds; `queueStatus` emitted.
- [ ] Token-auth across **all** routes (401 without token); Host/Origin rejection; exemptions limited to
      `/healthz` + static.
- [ ] Offline matrix: `GET /api/health/llm` flips offline; `llmStatus` emitted; local DuckDB/RAG/browse/jobs
      still respond while offline.
- [ ] Controllers: `models` (no secrets), `skills` (metadata only), `settings/llm-key` (write-only, never
      echoed), `health/llm`.
- [ ] Add-in jest: ModelSwitcher, ModeToggle, SkillList, OfflineBanner, queue indicator, KeySettings,
      StatusBar AI dot on `llmStatus`.

## Sign-off

| Run | OS | Date | Result | Notes |
|-----|----|------|--------|-------|
| T-591 | Windows desktop Excel | _pending_ | | §0 seven-step session; chain verified incl. skill_hash/run_mode |
| T-592 | Mac desktop Excel | _pending_ | | Keychain secret store + native paths are the risk |
| T-593 | Live provider, 2-provider switch (3×) | _pending_ | | key set via API; provider switch; skill behavior; offline pull/restore |
