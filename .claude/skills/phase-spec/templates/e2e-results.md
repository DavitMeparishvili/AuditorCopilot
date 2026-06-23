# Phase {{N}} — E2E Results & Checklist ({{TITLE}})

Manual end-to-end checklist for the §0 demo (`specs/PHASE_{{N}}_{{SLUG}}.md`). Run on Windows
desktop Excel (T-{{N}}91) and Mac desktop Excel (T-{{N}}92); rehearse live with a real provider
key (T-{{N}}93). Boxes are unchecked until executed.

## Preconditions

- [ ] <config / fixture / startup precondition>.
- [ ] Backend started; add-in built + sideloaded; `/healthz` green; audit chain verifies.

## Demo path (§0)

<Mirror the spec's §0 steps one-for-one, each as a checkable observable result.>

1. [ ] <§0 step 1 — observable result>.
2. [ ] <§0 step 2 — observable result>.

## Automated coverage (CI, LLM mocked)

The deterministic guarantees below are covered by `dotnet test` + `npm test` and gate the
build. **All Phase 1–{{PREV}} suites must remain green.**

- [ ] <guarantee from §6>.

## Sign-off

| Run | OS | Date | Result | Notes |
|-----|----|------|--------|-------|
| T-{{N}}91 | Windows desktop Excel | _pending_ | | §0 session; chain verified |
| T-{{N}}92 | Mac desktop Excel | _pending_ | | native-path / OS-specific risk |
| T-{{N}}93 | Live provider (3×) | _pending_ | | key via API; live rehearsal |
