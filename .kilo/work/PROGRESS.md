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

## CI/CD PR test gating (complete)

Plan: `.kilo/plans/1795987391259-ci-cd-pr-test-gating-plan.md`. Tier T2.
Branch: `ci/pr-test-gating` (PR #7, Draft). Commit `e9604f7`.

Done:
- One `ci.yml` with `build-test` (verify + coverage summary + artifact), `ledger`, `ui`
  jobs; `concurrency`, `permissions: contents: read`; `pr-check.yml` deleted.
- `verify-ui.sh` uses `playwright install --with-deps` when `GITHUB_ACTIONS=true`.
- `docs/CI.md` (checks + branch protection command), `AGENTS.md`, `.kilo/WORKFLOW.md`,
  `CHANGELOG.md` updated.

Observed:
- Local: `verify.sh --enforce-coverage` → 415+167 passed, 100% lines/branches,
  `verify: ok`; `verify-ui.sh` → 3 passed; `check-ledger.sh` → ok.
- Remote run 46312428477: all three checks pass; coverage artifact 237,664 B; summary
  step; browser `3 passed, 0 skipped`.
- Branch protection applied to `main`: strict required checks, no force-push/deletion.
- Negative gate: red probe PR #8 failed `build & test (coverage)` and `gh pr merge 8`
  exited 1; PR closed and branch deleted.

## Commodities/inventories/calendar — Slice 0 (complete locally)

Plan of record: `.kilo/plans/1795976866433-commodities-inventories-calendar-plan.md`.

- Fixed the stale in-flight cache task in `WebReadModel`: extracted internal
  `ReadThroughCache`, registers the in-flight placeholder before the load can start, and
  never leaves a completed task behind. Deterministic TTL/single-flight/failure/invalidate
  tests added (`ReadThroughCacheTests`, inline executor seam).
- Added `coverlet.collector` 6.0.4 to `EconData.Web.Playwright` to remove the
  solution-wide `--collect` warning.
- Evidence (observed): build 0 warnings/0 errors; 415 Core + 167 Web tests pass;
  `ExpiresAfterTtl` 20/20; `bash scripts/verify.sh --enforce-coverage` -> Core/Cli/Web
  100.0% lines and 100.0% branches, `verify: ok`; mutation (old registration ordering)
  fails `ExpiredEntry_ReloadsWhenLoadCompletesSynchronously` and `FailedLoad_IsNotCached`,
  restored clean.
- Next: land the Slice 0 PR; only then start Slice 1 (schema/catalog foundation).

## History

- Close all open issues + enforce coverage (complete).
- Sprint 3 close-out and verification hardening (complete; CI green).
