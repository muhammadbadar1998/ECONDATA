# Plan — UI Performance & Responsiveness

Source of record: `.kilo/plans/1795969096587-ui-performance-strategy.md`.
Branch: `perf/ui-responsiveness` (from `main` @ `24d2b18`).
Tier: **T3** for read-model/query/circuit design; **T2** for the UI/asset work.

## Status

P0 (0–6) and P1 (7–11 + async logging) shipped and verified. DuckDB pool (12) deferred.
See `PROGRESS.md` for observed output.

## Next slice (P2)

- 13 source-generated JSON + streaming large series/CSV.
- 14 chat token streaming with cancellation.
- 15 tree-shaken ECharts (needs a JS toolchain; still out of envelope).
- Manual UI checklist: Builder incremental refresh, bounded DOM, idle-runner traffic.
- DuckDB read-only pool with file-identity invalidation (deferred 12).

## Out of scope (all slices)

Blazor WASM/other UI frameworks, JS build toolchain, CDN assets, auth/multi-tenant,
ETL/entity/unit/aggregation/chat semantic changes, Playwright/bUnit, Builder schema
changes, non-additive API shape changes.

## Done (archive)

- UI performance P0 — P0 deliverables 0–6, tests, perf harness.
- Close all open issues + enforce coverage.
- Sprint 3 close-out; verification hardening; .NET 11 migration.
