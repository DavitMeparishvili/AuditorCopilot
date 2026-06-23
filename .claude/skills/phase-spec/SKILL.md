---
name: phase-spec
description: Scaffold and manage AuditorCopilot phase specs in specs/. Use when starting a new phase ("new phase N", "spec for phase N", "scaffold phase N") to create the PHASE_N_<NAME>.md spec doc and PHASE_N_E2E_RESULTS.md checklist from the locked house templates, or when closing one out ("mark phase N done", "tick the checkboxes", "sign off phase N") to flip checkboxes and fill the sign-off table.
---

# phase-spec

Manages the two-file-per-phase convention under `specs/`:

- `PHASE_N_<NAME>.md` — the spec doc, fixed §0–§10 skeleton.
- `PHASE_N_E2E_RESULTS.md` — the manual + automated checklist and sign-off table.

The point of this skill is **determinism**: every phase comes out with the same section
skeleton, the same conventions (`§0` cross-refs, `T-Nxx` task IDs, "do not re-litigate"
framing, unchecked `- [ ]` boxes), so the structure never has to be retyped or re-remembered.

Templates live in `templates/` beside this file. They are the source of truth — read them
verbatim and substitute placeholders; do not paraphrase the section structure.

## Operation: `new` — scaffold a phase

Trigger: "new phase N", "scaffold phase N <title>", "spec for phase N".

1. Resolve inputs:
   - `N` — phase number (integer).
   - `TITLE` — the phase title (e.g. `Vertical C: IFRS / Contract Q&A`, `v1 Cross-Cutting`).
     If not given, ask for it — do not invent one.
   - `SLUG` — `<NAME>` for the filename, UPPER_SNAKE_CASE derived from the title
     (e.g. `IFRS_CONTRACT_QA`, `CROSS_CUTTING`). Confirm if ambiguous.
   - `PREV` = `N-1`, `NEXT` = `N+1`.
2. Refuse to overwrite: if `specs/PHASE_N_*.md` already exists, stop and report it.
   Scaffolding is create-only.
3. Read `templates/spec.md` and `templates/e2e-results.md`. Substitute every placeholder:
   `{{N}}`, `{{PREV}}`, `{{NEXT}}`, `{{TITLE}}`, `{{SLUG}}`. Task IDs use the `T-{{N}}xx`
   block (e.g. phase 5 → `T-5xx`); E2E run IDs are `T-{{N}}91/92/93`.
4. Write both files:
   - `specs/PHASE_{{N}}_{{SLUG}}.md`
   - `specs/PHASE_{{N}}_E2E_RESULTS.md`
5. Leave all `- [ ]` boxes unchecked and all `_pending_` sign-off cells as-is — the phase
   hasn't been executed yet. Report the two paths created.

The skeleton is a scaffold to fill in, not finished content: the `<...>` angle-bracket
prompts inside each section mark what the author writes. Do not fabricate decisions, tasks,
or risks — leave the prompts for the human, or fill only what the user dictates.

## Operation: `done` — close out a phase

Trigger: "mark phase N done", "tick the boxes", "sign off phase N".

1. Open `specs/PHASE_N_E2E_RESULTS.md` (and the spec's §7 task list / §8 DoD if asked).
2. Flip `- [ ]` → `- [x]` **only** for items the user confirms are actually passing /
   complete. Never blanket-check everything — an all-green checklist that isn't true makes
   the document worthless. If status is unstated, ask which items passed, or leave them
   unchecked.
3. Fill the **Sign-off** table rows: replace `_pending_` Date with the run date, set
   `Result` (PASS/FAIL), and add Notes. Use today's date unless told otherwise.
4. Report what was checked vs. left unchecked, and any FAIL rows.

Do not edit acceptance criteria or section structure during `done` — only checkbox state
and the sign-off table.
