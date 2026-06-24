# ADR-005: Phase 5 Cross-Cutting — Presets, Skills, BYO-Key, Modes, Queue, Offline

**Status:** Accepted
**Date:** 2026-06-24
**Deciders:** Phase 5 implementation

In-task decisions made while building the cross-cutting product layer over the three verticals. Expands on
the fixed decisions in `specs/PHASE_5_CROSS_CUTTING.md` §2 (D60–D6B). No new vertical and no new math —
Phase 5 is breadth over the existing spine. The deterministic guarantees below are CI-gated with the LLM
mocked; the live §0 session is rehearsed in `specs/PHASE_5_E2E_RESULTS.md`.

## 1. Gateway resolver replaces the one-gateway-per-startup wiring (D61)

**Context.** Until now exactly one `ILlmGateway` was registered at startup (`Llm:Provider`), so switching
provider mid-session was impossible.

**Decision.** `ILlmGatewayResolver` (Core) + `LlmGatewayResolver` (Infra) hold a **lazy** gateway per
provider referenced by some preset. `Program.cs` registers one `ILlmGatewayProviderFactory` per provider;
each factory resolves its key and builds its gateway **on first use only**. `AgentRunner` depends on the
resolver and resolves **once** at run start, so an in-flight run finishes on its starting preset even if the
user switches. Adding a provider stays a config + factory registration change — Core is untouched.

**Consequences.** Both Anthropic and Gemini are reachable in one process. A preset whose provider has no key
is allowed at startup (the key may be set later via the API) and fails clearly at use time with a
`ConfigurationException` naming the missing credential — surfaced to the UI as a setup error, not a 500. The
single-gateway constructor is gone; all Phase 1–4 `AgentRunner` tests inject a one-line `StubGatewayResolver`
around their mock gateway.

## 2. Audit payload: non-null-append keeps old chains verifiable (D66)

**Context.** Migration v4 adds `skill_ids` / `skill_hash` / `run_mode`. `AuditStore.ComputeHash` hashes a
**fixed subset** of fields, so naively adding columns to the payload would invalidate every pre-Phase-5 row.

**Decision.** `skill_hash` and `run_mode` are appended to the hashed payload **only when non-null**;
`skill_ids` is stored but **not** hashed (it is implied by `skill_hash`). Pre-Phase-5 rows carry all three as
null → their serialized payload is byte-identical to before → `VerifyChain()` stays green across the upgrade.
`run_mode` is hashed because it changes which tools were available (a material part of how the entry was
produced). This non-null-append rule is **permanent**: future columns follow the same pattern to preserve old
chains.

**Migration coexistence.** `audit_log` is owned by `AuditStore.Initialize` (not a migration). To let a fresh
DB (where Initialize already creates the Phase 5 columns) coexist with the v4 `ALTER`, the `MigrationRunner`
treats `duplicate column name` and `no such table` on a migration as idempotent no-ops (the schema converges
either way) and records the version applied. `MigrationV4ChainCompatTests` builds a genuine v3-shaped DB to
prove an existing chain still verifies after the upgrade.

## 3. PII masking is honest, scoped, and off by default (D68)

**Context.** Firms asked for a pre-egress PII pass on payroll snippets, but regex masking is best-effort and
must never corrupt evidence.

**Decision.** `IPiiMasker` (Core) + `RegexPiiMasker` (Infra) run at the **single** `SearchDocumentsTool`
egress choke-point on **document-derived text only**. Masking affects only **what is sent to the LLM**; the
stored chunk, the index, and the **on-screen citation snippet stay unmasked** (the auditor must see the real
source to verify it). **Numeric SQL/DuckDB results are never masked** — they are the deterministic, citable
evidence. Off by default (`Security:PiiMasking:Enabled=false` → a NoOp masker is injected).

**Honest limits.** Regex masking **reduces** exposure of obvious PII (SSN/email/phone/IBAN); it is **not** a
guarantee and is documented as such. Firms needing a hard guarantee use BYO-tenant routing (Release 3).

## 4. BYO-key custody — OS credential store, honest threat model (D67)

**Decision.** `ISecretStore` (Core) with `DpapiSecretStore` (Windows `ProtectedData`/CurrentUser),
`KeychainSecretStore` (macOS `security` CLI), and a `FileSecretStore` dev/CI fallback (base64, logs a clear
"not encrypted" warning). Resolution order is **credential store → env → config**, so an installed app reads
the store while dev/CI keep using env vars unchanged. The key is set via `PUT /api/settings/llm-key`
(write-only, never echoed) and reported only as a boolean by `…/llm-key-status`.

**Honest threat model.** The store stops the key sitting in plaintext config and from casual inspection; a
native process running **as the same user** can still extract it (it can call DPAPI/Keychain as that user).
This is the same boundary as the session token — defend the disk and web-origin, not against same-user
malware. SQLCipher / application-level encryption at rest is a fast-follow.

## 5. Run-lock becomes a FIFO queue; approvals stay lock-exempt (D69)

**Decision.** `RunLockService` upgrades single-slot-reject → a FIFO queue: `TryAcquireOrEnqueue` starts the
run if idle (position 0) or enqueues it (position N≥1) returning a `Task` that completes with the CTS when the
run is promoted. `Release` drains the head and renumbers; `Cancel` removes a queued run (faulting its turn) or
cancels the active CTS. `QueuePositionChanged` drives the `queueStatus` SignalR event (position 0 = running).
Approvals/commits **never** acquire the lock (`/api/audit/commit` takes none), so a proposal can be approved
while a run streams. Cross-surface enforcement is automatic once Phase 6 connects the hub — the lock is a
backend singleton.

## 6. Offline = proactive probe + capability matrix (D6A)

**Decision.** `LlmHealthService` (`IHostedService` + singleton) probes the resolved default gateway on a
cadence (`Llm:HealthProbeSeconds`, 0 disables) and broadcasts `llmStatus { online }` on transition; the latest
state backs `GET /api/health/llm` and the add-in's AI dot + offline banner. The §16.2 matrix holds: file
browse, DuckDB queries, RAG retrieval, and indexing keep working offline (they never call the LLM); only the
agent turn is blocked, behind a clear banner. No prompt-queue-on-reconnect (deferred).

## 7. Modes are structural, prompt v6 is additive (D62/D6B)

**Decision.** `mode` (`agent` | `chat`, default `agent`) is enforced **structurally**: chat mode withholds
`emit_proposals` and `generate_confirmation_letters` from the tool set entirely (defs **and** dispatch), so
chat can never write — `answer_question` stays available (read-only). Prompt v6 extends v5 with
`{{enabledSkillInstructions}}` and `{{modeGuidance}}` placeholders, hashed exactly like the existing
substitutions so a skill toggle or mode change changes the prompt hash. v6 is used whenever skills are enabled
or `mode=chat`; otherwise the v2–v5 ladder applies and behavior is unchanged.

## 8. Skills are trusted firm-authored markdown, progressively disclosed (D63/D64/D65)

**Decision.** `SKILL.md` = YAML frontmatter (`name`, `description`, optional `knowledge_tier`) + a markdown
body (the instructions). `SkillRegistry` scans the global + per-engagement dirs and live-reloads via a
debounced `FileSystemWatcher` (parse failures skip-and-log, never crash). Only id/name/description/scope reach
the UI; full instructions load only when a skill is in the request's `enabledSkillIds`. `skill_hash =
SHA-256(` instruction texts ordered by id `)` pins exactly what the agent was told. Skill text is **trusted**
(not wrapped in the document-excerpt envelope), but the structural rails are unchanged — a hostile skill
cannot make the agent write without a diff card, bypass `SqlGuard`, or fabricate a citation (the
`aggressive-skill` fixture is the guard).
