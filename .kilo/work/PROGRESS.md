# Progress

## UI Performance & Responsiveness — P0 slice (complete)

Plan: `.kilo/plans/1795969096587-ui-performance-strategy.md` -> `.kilo/work/PLAN.md`.
Branch: `perf/ui-responsiveness`. Tier: T3 design / T2 UI.

Done (deliverables 0–6):
- 0 perf harness: `scripts/perf/seed.py` (1M obs in ~8 s) and
  `scripts/perf/measure.sh` (p50/p95, HTML bytes, dashboard `<script>` count).
- 1 lazy dashboard assets: removed GridStack/ECharts `<script>` tags from `App.razor`;
  added `wwwroot/js/asset-loader.js`; Builder reads fingerprinted URLs from `data-*`
  and loads them before importing `dashboard.js`.
- 2 Runner: poll only while a job runs (`PeriodicTimer`, stop on first non-running
  snapshot, restart on Start), status+log fetched concurrently, state/logs rendered
  only on change, keyed log lines.
- 3 virtualization: `<Virtualize>` + fixed-height scroll for Data series and Entities.
- 4 input isolation: `ChatComposer` skips the per-keystroke render; `DebouncedSearchBox`
  debounces entity search and cancels stale requests.
- 5 parallel loads: Overview (overview/lake/freshness, independent failures), Data
  (entities+coverage, series+snapshot), Runner (metrics+runs), Builder lookups.
- 6 compression + log noise: Brotli/Gzip response compression; `HttpLogFilter` skips
  static/hot job routes; NLog file targets keep files open.

Verification (observed):
- `dotnet build EconData.slnx` → 0 warnings / 0 errors.
- `bash scripts/verify.sh --enforce-coverage` → 557 tests pass; coverage 100% lines /
  100% branches; `verify: ok`.
- Baseline (1M synthetic obs, SQLite): overview p95 7.1 ms; coverage 251 ms;
  entities 866 ms; series 144 ms; snapshot 855 ms; freshness 108 ms; lake 1 ms.
  Coverage/entities/snapshot miss the plan budgets → drive the P1 query rewrites.

Next slice (P1): cached `WebReadModel`, entities/coverage/snapshot query rewrites,
in-process streaming pages, Builder incremental charts, server-push job updates,
DuckDB pool + async logging.

## History

- Close all open issues + enforce coverage (complete).
- Sprint 3 close-out and verification hardening (complete; CI green).
