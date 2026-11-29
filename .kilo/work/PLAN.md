# Plan — UI Performance & Responsiveness

Source of record: `.kilo/plans/1795969096587-ui-performance-strategy.md`.
Branch: `perf/ui-responsiveness` (from `main` @ `24d2b18`).
Tier: **T3** for read-model/query/circuit design; **T2** for the UI/asset work.

## Status

P0 (deliverables 0–6) shipped and verified. See `PROGRESS.md` for observed output.

## Next slice (P1)

- 7 cached async `WebReadModel` (single-flight, invalidation, off-circuit exec).
- 8 query rewrites for entities/coverage/snapshot to meet the latency budgets.
- 9 in-process reads + `[StreamRendering]` on read-only pages.
- 10 Builder incremental charts (dirty-set, `setOption`, shared datasets, downsample).
- 11 server-push job updates (`JobNotifier`).
- 12 DuckDB read-only pool + async logging.

## Out of scope (all slices)

Blazor WASM/other UI frameworks, JS build toolchain, CDN assets, auth/multi-tenant,
ETL/entity/unit/aggregation/chat semantic changes, Playwright/bUnit, Builder schema
changes, non-additive API shape changes.

## Done (archive)

- UI performance P0 — P0 deliverables 0–6, tests, perf harness.
- Close all open issues + enforce coverage.
- Sprint 3 close-out; verification hardening; .NET 11 migration.
