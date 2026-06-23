# Phase {{N}} Spec — {{TITLE}}

<One-paragraph framing: what this phase delivers and why it exists. End with a line tying
everything back to the §0 demo, e.g. "Everything in this spec exists to make that single
session true, testable, and not a prototype.">

## 0. The demo that defines "done"

<The concrete, end-to-end session that proves the phase is finished. Numbered steps, each a
real user action with the observable result. This is the spine the E2E checklist mirrors.>

1. **<Step name>** — <action → observable result>.
2. **<Step name>** — <action → observable result>.

---

## 1. Scope

### 1.1 In scope (Phase {{N}})

| Area | Deliverable |
|---|---|
| <area> | <what ships> |

### 1.2 Prerequisites (from Phases 1–{{PREV}} — all DoD items must be green)

| Prior output | What Phase {{N}} builds on |
|---|---|
| <P{{PREV}}:T-xxx ...> | <how this phase extends it> |

### 1.3 Explicitly out of scope (do not build, even if tempting)

- **<thing>** — <why deferred / where it lands>.

---

## 2. Fixed decisions for Phase {{N}} (do not re-litigate during execution)

| # | Decision | Rationale / source |
|---|---|---|
| D<nn> | **<decision in one bold clause.>** <details.> | <§ref / prior-art> |

---

## 3. Repository layout (additions to Phase {{PREV}})

```
AuditorCopilot/
  specs/
    PHASE_{{N}}_{{SLUG}}.md             ← this file
    PHASE_{{N}}_E2E_RESULTS.md          ← E2E checklist (T-{{N}}91)
  <new/changed paths, annotated with the decision/§ they implement>
```

---

## 4. Component specifications

<One subsection per component (§4.1, §4.2, …). For each: the seam/interface, the behavior,
the edge cases, and the decision (D<nn>) it realizes. This is the bulk of the spec.>

### 4.1 <Component>

<spec>

---

## 5. Golden dataset (fixtures — built before the code that consumes them)

<The fixtures every test depends on, and how they are generated/committed. Built first.>

---

## 6. Test plan (write alongside the code — §17, §13 Phase {{N}})

<The deterministic guarantees, grouped. These become the "Automated coverage" block in the
E2E results doc and gate the build.>

- <guarantee>

---

## 7. Task list

> **Conventions:** ID `T-{{N}}xx`; **Size** S ≈ ≤1 day, M ≈ 2–4 days, L ≈ 1 week+; **Deps** = must be complete.
> Prior-phase IDs referenced as `P1:`–`P{{PREV}}:`. Acceptance = the task is done when that statement is demonstrably true.

### Workstream A — Scaffolding, fixtures, migration, config

- [ ] **T-{{N}}01 · S · deps: <...>** <task>.
  *Acceptance:* <demonstrably-true statement>.

### Workstream B — <name>

- [ ] **T-{{N}}11 · M · deps: <...>** <task>.
  *Acceptance:* <...>.

### Workstream J — Integration, demo, close-out

- [ ] **T-{{N}}91 · L · deps: <B..I>** Cross-cutting E2E (mocked LLM, real Excel): the §0 session on Windows desktop Excel; create `specs/PHASE_{{N}}_E2E_RESULTS.md`.
  *Acceptance:* §0 session passes on Windows; `VerifyChain()` true.
- [ ] **T-{{N}}92 · S · deps: T-{{N}}91** Same E2E on **Mac desktop Excel**.
  *Acceptance:* checklist passes on Mac; deviations filed with `phase-{{N}}`+`mac` labels.
- [ ] **T-{{N}}93 · S · deps: T-{{N}}91** Live-provider rehearsal.
  *Acceptance:* runs live 3× consecutively.
- [ ] **T-{{N}}94 · S · deps: T-{{N}}93** Phase {{N}} close-out: README, ADR, design-doc checkboxes, Phase {{NEXT}} contract notes.
  *Acceptance:* a new developer reproduces §0 from the README; `PHASE_{{N}}_E2E_RESULTS.md` committed with sign-off; all Phase {{N}} checkboxes ticked.

### Dependency graph (summary)

```
<workstream → workstream deps>
```

Critical path: **<T-... → T-... → ...>**

---

## 8. Definition of done (Phase {{N}} gate)

1. §0 session passes live on Windows **and** Mac desktop Excel.
2. All automated suites in §6 are green in CI; **all Phase 1–{{PREV}} suites remain green**.
3. <decision-specific gate>.
4. Close-out merged: README, ADR, design-doc checkboxes ticked, Phase {{NEXT}} contract notes.

---

## 9. Risks specific to Phase {{N}} execution

| Risk | Watch-for / fallback |
|---|---|
| **<risk>** | <mitigation / required test> |

---

## 10. Contract notes for Phase {{NEXT}} to reuse

- **<contract>:** <what Phase {{NEXT}} can rely on and must not break>.
