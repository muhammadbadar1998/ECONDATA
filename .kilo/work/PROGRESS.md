# Progress

## UI Performance & Responsiveness — P0 + P1 (complete)

Plan: `.kilo/plans/1795969096587-ui-performance-strategy.md` -> `.kilo/work/PLAN.md`.
Branch: `perf/ui-responsiveness`. Tier: T3 design / T2 UI.

Done:
- P0 0–6 (harness, lazy dashboard assets, runner backoff, virtualization, input
  isolation, parallel loads, compression/log noise) — commit `60cff83`.
- P1 8 query rewrites — commit `2f423a8`. Coverage 251→129 ms, entities 866→47 ms,
  snapshot 855→2 ms p95 (all budgets met).
- P1 7+9 cached single-flight `WebReadModel`, in-process `[StreamRendering]` pages,
  read model invalidated on job completion — commit `d5e72f0`.
- P1 10 incremental Builder charts (dirty set, `setOption` replaceMerge, ≤500-pt
  downsample, ResizeObserver), 11 server-push job updates (`JobService.Changed` →
  Runner refresh, no polling), 12 async file logging — commit `91ff1c9`.
- P1 12 DuckDB read-only pool with `GoldFileStamp` invalidation; P2-13 source-generated
  `ApiJsonContext` + streamed `/api/series/export` CSV; Playwright browser suite — this
  slice.

Verification (observed):
- `bash scripts/verify.sh --enforce-coverage` → 576 tests, coverage 100% lines /
  100% branches, `verify: ok`.
- `bash scripts/verify-ui.sh` → 3 Playwright tests pass (stable over 3 runs).
- `measure.sh --label p1-final` (1M obs): cached endpoints p95 1.1–1.5 ms.

Deferred (per plan envelope): P2-14 chat token streaming (SSE + Ollama), P2-15
tree-shaken ECharts (JS toolchain).

## History

- Close all open issues + enforce coverage (complete).
- Sprint 3 close-out and verification hardening (complete; CI green).
