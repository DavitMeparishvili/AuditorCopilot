# ADR-004: Phase 4 IFRS / Contract Q&A — Local RAG

**Status:** Accepted
**Date:** 2026-06-22
**Deciders:** Phase 4 implementation

In-task decisions made while building Vertical C (Local RAG). Expands on the fixed decisions in
`specs/PHASE_4_IFRS_CONTRACT_QA.md` §2 (D51–D5C). Raw documents never leave the machine: parsing,
chunking, embedding, and retrieval are all local; only the question + retrieved snippets transit to the LLM.

## 1. PDF extraction — UglyToad.PdfPig (D51)

**Context.** We need per-page text + word-level bounding boxes, cross-platform, with no native dependency
and no cloud round-trip.

**Decision.** `PdfPigExtractor : IPdfExtractor` over `PdfPig` 0.1.14 (MIT, pure-managed). Words are grouped
into lines by baseline proximity so clause/heading structure survives for the chunker; word boxes are
carried through for citation highlighting. Table grouping is best-effort (line clustering) only — full
table-structure extraction and cloud Document Intelligence remain a later impl **behind the same
`IPdfExtractor` interface** (§1.3), so adding them never touches Core.

**Consequences.** `PdfPigExtractor` round-trips the golden `lease.pdf` (clause 4.2 text + `$12,000`
recovered; image-only PDFs report `HasTextLayer=false`). Messy real-world tables will under-extract — we
surface "low-confidence", never fabricate.

## 2. Vector index lives in a separate per-scope SQLite file (D54) — supersedes Phase 3 §10

**Context.** Phase 3 §10 predicted `document_chunks` would be **audit.db migration v3**. But §8.1 requires an
engagement to be deletable as a folder, and the index holds client snippet text — so it cannot live in the
per-user `audit.db`.

**Decision (supersedes Phase 3 §10).** The index lives in a regenerable sidecar per scope:
`{Engagement:RootPath}/.audit_index.db` and `{Rag:GlobalLibraryRoot}/.global_index.db`, each with its **own**
migration track (`index_schema_migrations`, v1). Only the operational **queue** (`embedding_jobs`) plus the
`tier` column on `source_files` went into audit.db as **migration v3** (D55). The immutable record of indexing
is a `document_indexed` entry in audit.db's hash chain (D56); the index DB itself is a cache (re-index =
delete-then-insert, no append-only trigger).

## 3. sqlite-vec vs. managed brute-force cosine (D54 risk, §9)

**Context.** The native `sqlite-vec` `vec0` extension load differs across Win/Mac/arch (load path, signing,
Gatekeeper) and the binary is not available in this build/CI environment.

**Decision.** Ship the **managed brute-force cosine scan** as the v1 default: child vectors are stored as a
float32 BLOB in `vec_chunks` and scanned in C# (`SqliteVecIndex`), with FTS5 (built into the bundled
`e_sqlite3`) for the keyword leg. This is the sanctioned §9 fallback and is correct + fast at v1 scale
(thousands of chunks). Vectors are L2-normalized, so cosine == dot product. Swapping in `vec0` later is an
isolated change behind `IDocumentIndex` and does **not** alter the retrieval contract.

**Consequences.** No native-lib load risk; the full hybrid pipeline (vec + FTS5 + RRF) is exercised in CI
without external binaries. `Rag:Vec0LibPath` is reserved for the future native path.

## 4. Embedding + tokenizer (D52, D5C)

**Decision.** `OnnxEmbedder : IEmbedder, ITokenizer` loads `all-MiniLM-L6-v2.onnx` (384-dim) via ONNX Runtime
and a `BertTokenizer` over the shipped `vocab.txt`; mean-pool over non-padding tokens + L2-normalize; hard
truncate at 256 tokens (the window is *why* we sub-chunk, D53). The embedder also **is** the tokenizer
`SubChunker` counts with, so "fits the window" is exact, not estimated.

**Determinism (D5C).** Embedding floats can differ in the last ulps across CPUs/ONNX builds, so tests assert
retrieval **ordering** and cosine **tolerance** (±1e-4), never raw float equality. Pin the ONNX Runtime
version (`Microsoft.ML.OnnxRuntime` 1.27.0) and the model/vocab; CI runs on a fixed image. The model
(~90 MB) + `vocab.txt` are **not committed** — see the dev path in the README. Live `OnnxEmbedder` tests are
gated on `AUDITORCOPILOT_TEST_ONNX_MODEL`; the deterministic pipeline (chunking, RRF, retrieval,
citation-or-refuse) is covered with a fake embedder so the suite stays green without the asset.

## 5. RRF parameters (D5A)

**Decision.** `RrfFusion` merges the vec and FTS5 lists by `score(c) = Σ 1/(k + rank_i(c))` with `k =
Rag:RrfK` (default 60), 1-based ranks, ties broken by `chunk_id` ordinal for determinism. Exact-token queries
(clause "4.2", `$12,000`, entity names) ride the FTS5 leg; semantic queries ride the vec leg. Defaults:
`VecTopK`/`FtsTopK` = 20, `FinalTopN` = 6, `FinalTopNMax` = 20.

## 6. Citation-or-refuse at a terminal tool boundary (D57)

**Decision.** `answer_question` is terminal and intercepted by `AgentRunner` like `emit_proposals`. Every
citation's `chunk_id` is back-verified against the chunk_ids a `search_documents` call returned earlier in the
run's trace; the model's asserted file/page/tier are **discarded** and re-derived from the trusted index
(`AnswerQuestionTool.Validate`). Zero citations or a fabricated chunk_id → R4 re-prompt (cap →
`HaltedMalformedOutput`). The refusal path is a plain-text turn → `CompletedWithMessage`, rendered as a
citation-less message visually distinct from a cited `AnswerCard`.

## 7. Prompt-injection defense is layered, not a filter (§8.3)

**Decision.** L1 demarcation (`<<<DOCUMENT EXCERPT … >>>` envelope + v5 system-prompt rule), L2 structural
(tool-only output, citation back-verification, no write/SQL path to the index), L4 detection
(`SuspiciousContentDetector` flags instruction-like patterns and rides the flag to the card). The detector
**never drops** a chunk — an auditor may legitimately need to read it. All outgoing snippet text passes
through a single choke-point in `SearchDocumentsTool` so Phase 5 PII masking inserts without touching
retrieval.

## 8. Golden fixtures — programmatic, not binary-committed (T-401)

**Decision.** `tools/make-golden-rag` builds `lease.pdf`, `ifrs16_policy.pdf`, `injection.pdf` programmatically
with PdfPig's writer (the same library that reads them), guaranteeing a text layer, plus the
`*_questions.json` and `expected_chunks.json` fixtures. Programmatic generation keeps the fixtures
repo-reproducible and diff-able; the committed PDFs are small. `expected_chunks.json` pins
tokenizer-independent facts (parent headings, the clause-4.2 page) and asserts the long clause splits into
≥ 2 children (small-to-big, DoD 6); exact child token counts are validated within tolerance by the live
embedder test.

## 9. System prompt v5 (D58)

`agent-system-v5.md` extends the latest letters prompt (v4) with RAG tool guidance, the untrusted-content
rule, the two-tier/conflict-surfacing rule, and mixed-query guidance. It is selected whenever the RAG tools
are registered; the prompt text is content-hashed into audit entries as for prior versions.
