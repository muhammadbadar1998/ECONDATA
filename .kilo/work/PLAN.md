# Plan — UI Performance & Responsiveness

Source of record: `.kilo/plans/1795969096587-ui-performance-strategy.md`.
Branch: `perf/ui-responsiveness` (from `main` @ `24d2b18`).
Tier: **T3** for read-model/query/circuit design; **T2** for the UI/asset work.

## Status

P0 (0–6), P1 (7–12), and P2-13 shipped and verified. Browser checks automate the former
manual UI checklist. P2-14/15 remain deferred per the plan envelope. See `PROGRESS.md`.

## Next slice (P2 remainder)

- 14 chat token streaming (SSE LLM contract + Ollama; optional).
- 15 tree-shaken ECharts (needs a JS toolchain; out of envelope).
- Optional: tighten Playwright into CI with `scripts/verify-ui.sh`.

## Out of scope (all slices)

Blazor WASM/other UI frameworks, JS build toolchain, CDN assets, auth/multi-tenant,
ETL/entity/unit/aggregation/chat semantic changes, Playwright/bUnit, Builder schema
changes, non-additive API shape changes.

## Done (archive)

- UI performance P0 — P0 deliverables 0–6, tests, perf harness.
- Close all open issues + enforce coverage.
- Sprint 3 close-out; verification hardening; .NET 11 migration.
