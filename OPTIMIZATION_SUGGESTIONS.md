# Frontier-Token Cost Optimization Suggestions

**Date:** 2026-06-14
**Author:** davit.meparishvili@tipalti.com
**Context:** Review of whether the DuckDB-for-math + local-ONNX-embeddings design makes the
solution economical on frontier-LLM tokens, and where further savings remain.

---

## Verdict

The two foundational decisions — **DuckDB for all math** and a **local ONNX embedding model
for the vector store** — are the correct macro-level moves. They eliminate the two costs that
would otherwise blow up a frontier bill, and I would not change either.

But those decisions alone do **not** make the solution "as cheap as possible." The dominant
remaining frontier-token cost lives in the **agent loop**, not the data layer, and the single
biggest lever (prompt caching) is currently unused.

---

## What the two decisions already buy us (keep these)

### DuckDB-for-math kills in-context data
- The LLM never ingests the dataset. It emits a ~200-token SQL string; DuckDB executes against
  the raw file in place (§6.5) and returns a handful of aggregated rows.
- At the stated scale (500k–millions of rows) pasting data into the prompt is impossible and
  would cost dollars *per turn*. This converts an unbounded cost (dataset size) into a bounded one.
- "Deterministic math" and "cheap" are the **same** decision here — the LLM-never-computes rule
  (§8.2) is what keeps the data out of context.

### Local embeddings kill per-chunk egress cost
- Embedding is a per-token charge on every chunk of every document, every time you index. Local
  ONNX (`all-MiniLM-L6-v2`) makes that $0.
- The query is embedded locally too, and only top-k retrieved chunks egress (§6.6), so per-question
  frontier cost is bounded by `k`, not by corpus size.

---

## Where tokens are actually still spent (the real bill)

Findings from the current implementation:

1. **The agent loop re-transmits a growing context every turn.**
   `AgentRunner` runs up to `MaxIterations = 15` turns (`AgentOptions.cs:5`). Each turn calls
   `gateway.CompleteAsync` with the *entire* `messages` list, which grows every iteration — every
   prior tool call and tool result is appended (`AgentRunner.cs:229-230`) and re-sent. A 6-turn run
   costs roughly the **sum** of a monotonically growing prompt, not 6× a fixed prompt. This is the
   real per-run cost driver.

2. **No prompt caching anywhere.**
   The system prompt (Phase 2 includes the full `registeredFilesSummary`) plus the full
   tool-definition schemas (including the verbose `emit_proposals` JSON schema) are static within a
   run, yet are re-sent and re-billed at full input price on every one of up to 15 turns. Both
   Anthropic and Gemini support caching that static prefix at ~10% of input cost. **Biggest miss.**

3. **`RowCap = 100_000` is a row guard, not a token guard.**
   `DuckOptions.cs:7` caps DuckDB result *size*, but if the model writes a non-aggregating
   `SELECT *` instead of a `GROUP BY`, the tool result fed back into context (and re-sent every
   subsequent turn, per #1) can be enormous. Token cost is one bad query away from a spike; nothing
   in the loop truncates tool output before it enters `messages`.

> Note: the skills system already applies the right discipline — progressive disclosure puts only
> `name`+`description` in context until a skill is selected (§6.8). The gap is that the same
> discipline is not yet applied to the loop's accumulated tool results or to the static prefix.

---

## Recommended optimizations (in order of $-impact per unit of effort)

1. **Add prompt caching to both gateways.** Cache the system prompt + tool definitions (ideally the
   stable conversation prefix). Largest, easiest win given a 15-turn loop.

2. **Cap and/or summarize tool results before appending to `messages`.** Truncate large SQL/RAG
   payloads, or keep only the latest turn's full result and replace older ones with a reference.
   Stops context from ballooning across iterations.

3. **Make the row cap token-aware**, or have `SqlGuard` prefer rejecting non-aggregating queries so
   a `SELECT *` cannot become a context bomb.

4. **Difficulty-based model routing** (already scoped as Release 2, §4.2). Route simple lookups to a
   cheaper preset (`gemini-flash-lite` / `haiku`) and reserve heavy models for workpaper drafting.
   Manual presets already exist (§6.2); auto-routing makes the cheap path the default. This is a
   multiplier on everything above.

---

## Bottom line

The architecture is **economical by construction** — DuckDB and local embeddings are correct and
should stay. "Cost as little as possible," however, is a property of the **agent loop**, and that is
where the current implementation still has real, cheap wins left. **Do prompt caching first.**
