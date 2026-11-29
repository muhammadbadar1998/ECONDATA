# UI Performance & Responsiveness Plan

Baseline: `main` @ `24d2b18`. This re-baselines the earlier draft (which was written on
`feat/data-export-csv`) against current `main`.

Status: P0 shipped on `perf/ui-responsiveness` (2026-11-29). P1/P2 remain.
This re-baselines the earlier draft (which was written on
`feat/data-export-csv`) against current `main`.

## Decision and tier

- Envelope: **Blazor Server, no new JavaScript toolchain, keep vendored assets, preserve the
  public `/api/*` contract.** CDN-free.
- Tier: **T3** for the read-model, caching, query, and circuit-concurrency design; **T2** for
  the mechanical UI/asset work. Escalate any uncertain query-plan or circuit-blocking change
  back to T3 before implementing.

## Branch and delivery

- Before implementation, create a new branch from `main`:
  `git switch -c perf/ui-responsiveness`. Do **not** implement or commit directly on `main`.
- Keep each phase/vertical slice in its own commit and run the verification ledger before
  moving on.
- When the plan is complete, update `CHANGELOG.md` for user-facing changes, commit with a
  conventional message such as `perf(web): reduce UI latency and payload`, push the branch,
  and open a **Draft PR** with `gh pr create --draft`.
- The PR body must include the observed verification-ledger results, the tier used, and the
  before/after performance numbers from the perf harness.
- Merge only after review and green CI. Never push the implementation directly to `main`.

## 1. Findings (evidence on `main`)

| ID | Finding | Evidence | Impact | Fix |
|---|---|---|---|---|
| F1 | Dashboard libraries load on every route | `Components/App.razor:21-22` loads GridStack (93 KB) and ECharts (1.12 MB) before `blazor.web.js` at line 23; `ResourcePreloader` at line 8 | Delays circuit start and first data fetch on every page except Builder | Remove from `App.razor`; lazy-load only on Builder |
| F2 | Read-only pages call their own API over loopback | `Overview.razor:100-143`; `Data.razor:142-189`; `Metrics.razor:74-92`; `Entities.razor:84-106`; `Runs.razor:70-88`; `Lake.razor:112-131`; `Builder.razor:246-267,347-366,382-551` | Extra TLS/middleware/logging hop, JSON serialize+parse, new DB connection, sequential awaits | Cached async `WebReadModel` shared by pages and endpoints; run misses off the circuit thread |
| F3 | Entity summary is O(entities x observations) | `AnalyticsService.cs:270-325` counts aliases and observations with a correlated subquery per entity over `v_observations_all` | Data and Builder loads scan observations repeatedly | Pre-aggregated CTEs + cache |
| F4 | Coverage query repeats derived counts per metric | `AnalyticsService.cs:85-128` joins all observations and runs two correlated `dbe_derived_observations` subqueries per metric | Metrics page, Data lookups, and Builder coverage widgets all pay it | Pre-aggregate raw and derived counts, then left-join |
| F5 | Latest-snapshot view recomputes a global MAX | `sql/sqlite/schema.sql:239-263`, `sql/duckdb/schema.sql:180-203`; used by `GetLatestSnapshot` (`AnalyticsService.cs:185-238`) and `RankEntities` (`:240-268`) | Every snapshot/ranking call scans the raw+derived UNION and groups it | Specialized filtered query; cache unfiltered results |
| F6 | Runner polls and re-renders unconditionally | `Runner.razor:264-322` polls every 750 ms forever with two sequential HTTP calls; `StateHasChanged` every tick at `:300`; log is one 300-line `<pre>` at `:169-172` | ~160 requests/min when idle; full-page diff every 750 ms during a job | Back off/stop when idle, concurrent fetch, render only on change, keyed/virtualized log; P1 server push |
| F7 | Long tables render every row | `Data.razor:66-75` (all series points); `Entities.razor:58-70` (up to 500); `Metrics.razor:41-63`; `Runs.razor:42-56`; `Lake.razor` tables | Large DOM and HTML diffs per interaction; scroll jank | `<Virtualize>` with fixed-height scroll; paging for series; lower defaults |
| F8 | Keystrokes rerender whole pages | `Chat.razor:57-60` uses `@bind:event="oninput"`; `Entities.razor:17` too | Every keystroke is a circuit round-trip plus transcript/table diff | Isolate inputs in child components; bind on change; debounce search |
| F9 | Builder recreates every chart on refresh | `wwwroot/js/dashboard.js:76-94` disposes/re-inits all charts; `Builder.razor:304-308` sends all options whenever `_chartVersion` changes; `BuildChartsJson` re-parses JSON at `:592-598` | Flicker, layout thrash, large interop payloads | Per-widget state; update only dirty charts; share datasets; downsample |
| F10 | Catalog/entity data is refetched per page/widget | `Program.cs:56-57` registers catalog/seed singletons, but pages still call `/api/catalog/metrics`; `Data.razor:156` and `Builder.razor:353` fetch up to 1000 entities; Builder refetches coverage/freshness/runs per widget | Repeated JSON and DB work for unchanged data | Read-model cache; one shared fetch per Builder refresh |
| F11 | Request and job logging add I/O noise | `Program.cs:140-151` logs every request at INFO; `LoggingSetup.cs:60-87` writes each event to three file targets with `KeepFileOpen = false` | File open/close per event; polling floods logs; sync I/O on request threads | Skip hot/static routes in HTTP logging; async NLog wrapper; keep files open |
| F12 | No dynamic response compression/cache | `Program.cs:162` configures `MapStaticAssets` only; no `UseResponseCompression` or read cache | Full JSON payloads cross the wire; identical reads re-run queries | Brotli/Gzip for JSON/HTML/CSV; read-model cache |
| F13 | Prerender cannot use the loopback client | `Lake.razor:110-112` documents the limitation; all pages defer reads to `OnAfterRenderAsync` | User sees "Loading..." until the circuit is live, then data arrives | In-process reads + `[StreamRendering]` on read-only pages |

## 2. Target architecture

```text
Read pages:  Blazor component -> WebReadModel (cache, single-flight, off-circuit)
             -> AnalyticsService -> SQLite or DuckDB gold

API:         /api/* -> WebReadModel (same cached path) -> AnalyticsService

Builder:     Blazor -> WebReadModel + DashboardLayoutStore
             -> lazy-loaded GridStack/ECharts -> incremental chart updates

Runner:      Blazor -> JobService (start/cancel/snapshot)
             -> coalesced JobNotifier -> circuit render

Chat:        Blazor -> /api/chat (LLM latency dominates; keep it off-circuit)
```

Keep `/api/*` for external callers and existing tests. Pages stop calling their own API for
reads; Chat stays on the API because the model call is long-running and already async.

## 3. Deliverables and ordered tasks

Status (2026-11-29): **P0 (0–6), P1 (7–12), and P2-13 shipped** on
`perf/ui-responsiveness`. The DuckDB read-only pool now invalidates on gold-file identity
(length/write time + WAL) so a `lake rebuild` swap is safe. Browser checks live in
`tests/EconData.Web.Playwright` (`scripts/verify-ui.sh`). P2-14 (chat token streaming) and
P2-15 (tree-shaken ECharts) remain deferred per the plan's own envelope.

Impact = user-perceived latency/responsiveness; effort = relative engineering risk.

### P0 — measure, then ship quick wins

| # | Deliverable | Target files | Done when |
|---|---|---|---|
| 0 | Baseline harness and budgets | `scripts/perf/seed.py`, `scripts/perf/measure.sh` (new) | A scratch DB with >=1M observations and cold/warm p50/p95 recorded for overview, coverage, entities, series, snapshot, freshness, lake status |
| 1 | Lazy-load GridStack/ECharts on Builder | `App.razor`, `Builder.razor`, `wwwroot/js/asset-loader.js` (new) | Non-Builder HTML contains no dashboard script references; Builder still initializes, drags, resizes, and charts |
| 2 | Runner backoff and change detection | `Runner.razor`, optional `Runner.razor.cs`/poller helper | Idle Runner makes 0 job requests over 30 s; during a job it renders only when status/log changes; log is keyed lines, not one giant string |
| 3 | Virtualize/cap long tables | `Data.razor`, `Entities.razor`, `Metrics.razor`, `Runs.razor`, `Runner.razor` + CSS | No table renders more than ~100 rows in the DOM; scrolling a large series is smooth |
| 4 | Isolate inputs and debounce search | `Chat.razor` (new `ChatComposer`), `Entities.razor` | Typing in Chat does not produce a server render per keystroke; live entity search cancels prior requests |
| 5 | Parallelize independent page loads | `Overview.razor`, `Data.razor`, `Runner.razor`, `Builder.razor` | Independent reads start together; one failing section does not blank its siblings |
| 6 | Compression and logging noise | `Program.cs`, `LoggingSetup.cs` | `/api/overview` returns `Content-Encoding: br`; static/vendor and hot job routes no longer flood INFO logs |

### P1 — structural improvements

| # | Deliverable | Target files | Done when |
|---|---|---|---|
| 7 | Cached async read model | `Services/WebReadModel.cs` (new), `Program.cs`, `JobService.cs` | Pages and endpoints share cached reads; single-flight verified; cache invalidates on job completion/file change; DB work never runs on the circuit thread |
| 8 | Rewrite expensive queries | `AnalyticsService.cs` | Entities/coverage use pre-aggregated CTEs; filtered snapshot avoids the global view; SQLite and gold parity tests pass; cold budgets met or measured reason recorded |
| 9 | In-process pages + streaming render | Overview/Data/Metrics/Entities/Runs/Lake components | Reads happen in `OnInitializedAsync` via `WebReadModel`; `[StreamRendering]` paints data before the circuit is fully interactive |
| 10 | Builder incremental charts | `Builder.razor`, `wwwroot/js/dashboard.js`, `Builder.razor.css` | Refreshing one widget updates only that chart (`setOption`, no dispose); shared datasets fetched once; line series <=500 points; `ResizeObserver` resizes charts |
| 11 | Server-push job updates | `Services/JobNotifier.cs` (new), `JobService.cs`, `Runner.razor` | Runner receives coalesced status/log updates without polling; polling remains a fallback; no leaked subscriptions |
| 12 | DuckDB pool + async logging | `Lake/GoldTier.cs`, `LoggingSetup.cs` | Read-only DuckDB connections are pooled/bounded; NLog file writes are async or keep files open; no per-event open/close on the request path |

### P2 — optional/deeper

| # | Deliverable | Target files | Done when |
|---|---|---|---|
| 13 | Source-generated JSON + streaming large responses | `Serialization/JsonDefaults.cs`, API endpoints | DTOs use a `JsonSerializerContext`; large series/CSV stream without buffering |
| 14 | Chat token streaming | `Chat.razor`, `/api/chat` | First token renders progressively; cancellation stops the model call |
| 15 | ECharts modular/tree-shaken build | asset pipeline | Deferred: requires a JS toolchain, which this envelope excludes |

## 4. Implementation notes

### 4.1 Assets and payloads

- Remove the two dashboard `<script>` tags from `App.razor`. Keep `blazor.web.js`.
- Add `wwwroot/js/asset-loader.js`:
  - `loadScript(url)` injects a `<script>`, dedupes concurrent loads per URL, resolves on
    `load`, rejects on `error`.
  - `loadDashboardAssets()` loads GridStack and ECharts, then the caller imports
    `dashboard.js`.
- In `Builder.razor`, render the fingerprinted URLs as data attributes:
  `@Assets["vendor/gridstack/gridstack-all.js"]`, `@Assets["vendor/echarts/echarts.min.js"]`,
  and `@Assets["js/dashboard.js"]`. `TryImportModuleAsync` awaits the loader before importing
  the module and calling `initGrid`.
- Compression in `Program.cs`:
  `AddResponseCompression` with `EnableForHttps = true` and MIME types for
  `application/json`, `text/html`, `text/csv`, `image/svg+xml`; call `UseResponseCompression`
  before static files/endpoints. Verify `MapStaticAssets` already compresses static files.
- Payload:
  - Add `limit`/`offset` to `/api/series` for the Data table; keep the default behavior for
    existing callers.
  - Downsample Builder line charts to <=500 points before interop; keep full data for tables.
  - Send only dirty chart options; use `IJSStreamReference` for large payloads.
  - Keep the entity lookup cap; replace the 1000-option Data select with a debounced
    typeahead when practical.

### 4.2 Rendering

- `<Virtualize>` needs a fixed-height scroll container:
  `height: 60vh; overflow-y: auto`. For tables use `SpacerElement="tr"` and `@key` per row.
- Data series: virtualize first; add server paging only if the HTML diff/payload still
  exceeds budget.
- Runner log: keyed lines in a scrollable container (`@key="entry.Sequence"`), capped at 300.
- Runner change detection: keep `_lastRenderedStatus` and `_lastRenderedLogSequence`; call
  `StateHasChanged` only when either changes. Compare record fields or use the immutable
  `JobStatus` snapshot.
- Chat: extract `ChatComposer` owning the input; bind on change; Enter invokes
  `EventCallback<string>` with the current local value. This prevents transcript diffs per
  keystroke.
- CSS: add `contain: content` to widget/chart cards; keep explicit chart heights; do not
  re-init GridStack for data-only changes.

### 4.3 Read model and state

- `WebReadModel` (Web layer) wraps `AnalyticsService`; Core stays free of ASP.NET caching.
- Suggested surface:
  `GetOverviewAsync`, `GetCoverageAsync`, `GetEntitiesAsync`, `GetRunsAsync`,
  `GetSeriesAsync`, `GetSnapshotAsync`, `GetFreshnessAsync`, `GetLakeStatusAsync`.
- Cache policy:
  - Small/reused results: overview, coverage, freshness, runs, lake status, unfiltered
    entity summaries, snapshot/ranking per filter key.
  - TTL 15-30 s as a backstop; include a data-version token in the key.
  - Invalidate on `JobService` completion (succeeded/failed/cancelled) and when SQLite/gold
    file mtimes change (covers CLI writes).
  - Single-flight with `Lazy<Task<T>>`; do not cache exceptions.
- Off-circuit execution:
  - `AnalyticsService` is synchronous. Run cache misses through a bounded executor
    (`Task.Run` + `SemaphoreSlim`, or a `ConcurrentExclusiveSchedulerPair`) and `await` the
    result. Never call a sync query from a render/lifecycle method on the circuit.
- Page state:
  - Immutable snapshots (`IReadOnlyList<T>`, records); one `CancellationTokenSource` per
    load; cancel on dispose/navigation.
  - Load sections in parallel with per-section try/catch. Overview currently aborts lake and
    freshness if the overview call fails (`Overview.razor:107-142`).
  - Remove manual `StateHasChanged` where the framework already renders after lifecycle
    completion; keep it only in background loops.

### 4.4 Query rewrites

- `GetEntities`: pre-aggregate then join once:
  `alias_counts (entity_id, COUNT(*))`, `obs_counts (entity_id, COUNT(*))` over
  `v_observations_all`, left-join to `dbe_entities`, then apply `q`/`type`/order/limit.
- `GetMetricCoverage`: pre-aggregate raw observations per metric
  (`COUNT(DISTINCT entity_id)`, `COUNT(*)`, `MIN/MAX(start_date)`) and derived observations per
  metric (`COUNT(DISTINCT entity_id)`, `COUNT(*)`), then left-join `dbe_metrics`. Remove the
  per-metric correlated subqueries.
- `GetLatestSnapshot`: for entity/metric filters, query raw and derived tables directly with
  `ORDER BY start_date DESC LIMIT` and union the winners; do not run the global view. For
  unfiltered calls, cache the result or use a window-function ranking (`ROW_NUMBER() OVER
  (PARTITION BY metric_id, entity_id ORDER BY start_date DESC)`).
- `GetFreshness`, `GetOverview`, `GetGrowth`: cache results; keep the existing C# YoY/CAGR
  semantics.
- Indexes: SQLite's unique `(metric_id, entity_id, start_date, end_date)` already covers
  metric/entity series and latest-per-entity; entity counts use
  `idx_dbe_observations_entity` and the derived indexes. Do not add redundant indexes; only
  add one if `EXPLAIN QUERY PLAN` shows a gap. DuckDB has no secondary indexes; reduce scans
  and cache instead.

### 4.5 Runner

- P0: poll only while a job is running; use one `PeriodicTimer`; fetch status and log
  concurrently; stop when idle; render only on change.
- P0: keyed log lines; cap at 300; keep scroll position unless the user is at the bottom.
- P1: `JobService` raises coalesced change notifications (>=250 ms batching). Runner
  subscribes in `OnInitialized`, unsubscribes in `Dispose`, and marshals with `InvokeAsync`.
  Polling remains the fallback. Start/cancel can call `JobService` directly.

### 4.6 Builder

- `ChartState { string OptionJson; bool Dirty; }` per widget; only dirty entries are sent.
- JS `renderCharts`:
  - Existing chart: `setOption(option, { notMerge: true, lazyUpdate: true })`.
  - New chart: `echarts.init` + `setOption`.
  - Dispose only on widget removal.
- Fetch shared datasets once per refresh and derive widget options from them. Use
  single-flight cache entries to avoid duplicate coverage/freshness/runs queries.
- Add a debounced `ResizeObserver` on chart containers; keep GridStack `resizestop` as a
  fallback.
- Line options: `sampling: 'lttb'` and server-side downsampling to <=500 points.

## 5. Target files

| Path | Change |
|---|---|
| `src/EconData.Web/Components/App.razor` | Remove dashboard script tags |
| `src/EconData.Web/Components/Pages/Builder.razor` | Asset loader, per-widget state, shared data, direct store/read model |
| `src/EconData.Web/Components/Pages/Builder.razor.css` | Containment/explicit chart sizing |
| `src/EconData.Web/Components/Pages/Overview.razor` | Parallel independent loads, read model, streaming |
| `src/EconData.Web/Components/Pages/Data.razor` | Parallel loads, paging/virtualization, cancellation |
| `src/EconData.Web/Components/Pages/Metrics.razor` | Read model, streaming, virtualization |
| `src/EconData.Web/Components/Pages/Entities.razor` | Read model, virtualization, debounced search |
| `src/EconData.Web/Components/Pages/Runs.razor` | Read model, streaming, virtualization |
| `src/EconData.Web/Components/Pages/Lake.razor` | Read model, streaming |
| `src/EconData.Web/Components/Pages/Runner.razor` | Backoff/change detection, keyed log, notifications |
| `src/EconData.Web/Components/Pages/Chat.razor` | Extract composer; bind on change |
| `src/EconData.Web/Services/WebReadModel.cs` | New cached async read facade |
| `src/EconData.Web/Services/JobNotifier.cs` | New coalesced notifications (P1) |
| `src/EconData.Web/Services/JobService.cs` | Raise notifications / invalidation on completion |
| `src/EconData.Web/wwwroot/js/asset-loader.js` | New deduping loader |
| `src/EconData.Web/wwwroot/js/dashboard.js` | Incremental chart updates, ResizeObserver |
| `src/EconData.Web/Program.cs` | DI, compression, logging filters, endpoint wiring |
| `src/EconData.Core/Analytics/AnalyticsService.cs` | Query rewrites, paging, filtered snapshot |
| `src/EconData.Core/Logging/LoggingSetup.cs` | Async/keep-open file targets (P2) |
| `src/EconData.Core/Lake/GoldTier.cs` | Read-only connection pool (P2) |
| `scripts/perf/seed.py`, `scripts/perf/measure.sh` | New reproducible perf harness |
| `tests/EconData.Tests/AnalyticsServiceTests.cs` | Query parity/paging/filtered snapshot |
| `tests/EconData.Tests/GoldAnalyticsTests.cs` | Gold query parity |
| `tests/EconData.Web.Tests/WebReadModelTests.cs` | Cache/single-flight/invalidation |
| `tests/EconData.Web.Tests/InteractivePagesTests.cs` | No dashboard scripts on non-Builder routes |
| `tests/EconData.Web.Tests/JobServiceTests.cs` | Invalidation/notification behavior |
| `tests/EconData.Web.Tests/RunnerPollingTests.cs` | Backoff/change detection (if extracted) |

## 6. Verification and validation

### Test plan

- `WebReadModelTests`: cache hit, invalidation, single-flight, exceptions not cached, DB work
  not on the caller's synchronization context.
- `AnalyticsServiceTests`/`GoldAnalyticsTests`: parity for rewritten entities/coverage/
  snapshot queries on SQLite and gold; paging.
- `InteractivePagesTests`: non-Builder routes do not reference `echarts.min.js` or
  `gridstack-all.js`; all routes still render 200; interactive markers still present.
- `JobServiceTests`: invalidation callback and change notification fire on success, failure,
  and cancellation; no notification leak.
- Mutation proofs for absence assertions: idle polling, no dashboard scripts, cache
  invalidation. Break the guard, observe failure, restore, observe pass.

### Perf harness

- `scripts/perf/seed.py --db-path /tmp/econdata-perf.db --observations 1000000` creates a
  scratch DB after `init-db`.
- `scripts/perf/measure.sh` starts the app with `ECONDATA_SQLITE_PATH` set to the scratch DB,
  runs 20 iterations per endpoint with `curl -w '%{time_total}'`, and prints p50/p95 plus
  HTML bytes and dashboard-script references.
- Initial budgets (calibrate after baseline):
  - `/api/overview` warm p95 < 100 ms, cold < 300 ms.
  - `/api/coverage` p95 < 150 ms.
  - `/api/entities?limit=1000` p95 < 200 ms.
  - `/api/snapshot?entity=USA&metric=gdp_usd&limit=10` p95 < 50 ms.
  - `/api/lake/status` p95 < 200 ms.
  - Non-Builder first interactive time reduced by >=40% in DevTools.

### UAT commands

```bash
dotnet build EconData.slnx
dotnet test EconData.slnx --filter "FullyQualifiedName~EconData.Tests"
dotnet test EconData.slnx --filter "FullyQualifiedName~EconData.Web.Tests"
dotnet format EconData.slnx --verify-no-changes

python3 scripts/perf/seed.py --db-path /tmp/econdata-perf.db --observations 1000000
ECONDATA_SQLITE_PATH=/tmp/econdata-perf.db bash scripts/perf/measure.sh --label after

curl -s http://127.0.0.1:5000/ | grep -E "echarts|gridstack"   # expect no output
curl -sI -H "Accept-Encoding: br" http://127.0.0.1:5000/api/overview | grep -i content-encoding

dotnet run --project src/EconData.Cli -- check-db --db-path /tmp/econdata-perf.db
ECONDATA_LAKE_DIR=/tmp/econdata-lake dotnet run --project src/EconData.Cli -- lake status
```

### Manual UI checklist

- Overview: tiles and lake/freshness render independently; a failed freshness call leaves the
  rest intact.
- Data: thousands of observations scroll smoothly; only visible rows are in the DOM; Load
  cannot double-submit.
- Metrics/Entities/Runs: smooth scrolling; debounced search if enabled.
- Runner: no requests while idle; start a job -> progress/log within ~2 s; cancel works; log
  does not reset scroll unnecessarily.
- Builder: add/drag/resize/refresh/edit/remove; refreshing one widget updates only that chart
  without flicker; errors stay inline.
- Chat: typing does not cause a request per keystroke; Ask/Enter works; backend-down message
  still renders.

### Verification ledger

Rows start as TODO; every row must hold observed output before the plan is complete.

| Deliverable | Command | Expected | Observed |
|---|---|---|---|
| Baseline perf | `python3 scripts/perf/seed.py --db-path /tmp/econdata-perf.db --observations 1000000 && ECONDATA_SQLITE_PATH=/tmp/econdata-perf.db bash scripts/perf/measure.sh --label baseline` | p50/p95 recorded | overview p95 7.1ms; coverage 251.0ms; entities 866.5ms; series 144.5ms; snapshot 854.9ms; freshness 108.2ms; lake 1.0ms; `/` 7910 B, 0 dashboard script tags |
| Build | `dotnet build EconData.slnx` | 0 warnings / 0 errors | 0 / 0 |
| Core tests | `dotnet test ... --filter "FullyQualifiedName~EconData.Tests"` | pass | 407 passed |
| Web tests | `dotnet test ... --filter "FullyQualifiedName~EconData.Web.Tests"` | pass | 150 passed (incl. new asset/compression/filter tests) |
| Format | `dotnet format EconData.slnx --verify-no-changes` | clean | clean |
| Coverage gate | `bash scripts/verify.sh --enforce-coverage` | 100% lines, >=90% branches | 100% lines / 100% branches (Core, CLI, Web) |
| No dashboard scripts on non-Builder routes | `AssetAndCompressionTests` + `curl` | no `<script>` tags | 0 script tags on all non-Builder routes; Builder uses `data-*` lazy URLs |
| Compression | `curl -sI -H 'Accept-Encoding: br' .../api/overview` | `Content-Encoding: br` | br (test asserts header) |
| Idle Runner traffic | 30 s HTTP-log capture on `/runner` | 0 `/api/jobs` requests | not run (needs a live circuit); loop now stops on the first non-running snapshot and restarts on Start |
| Entities latency | `curl -w` x20 | p95 < 200 ms | 866.5 ms (budget miss; P1 query rewrite) |
| Coverage latency | `curl -w` x20 | p95 < 150 ms | 251.0 ms (budget miss; P1 query rewrite) |
| Snapshot latency | `curl -w` x20 | p95 < 50 ms | 854.9 ms (budget miss; P1 filtered snapshot) |
| Bounded DOM | DevTools row count | <=100 rendered rows | not run (manual); `<Virtualize>` added to Data/Entities |
| Builder incremental refresh | Manual UI | only changed chart updates | P1 (not in this slice) |
| Cache invalidation | Start job, wait, reload | fresh counts | P1 (not in this slice) |
| Mutation proof: idle polling | Re-enable idle poll | test fails | not run (no live-circuit test harness) |
| Mutation proof: no dashboard scripts | Re-add ECharts to `App.razor` | test fails | not run in this slice |
| Mutation proof: cache invalidation | Skip invalidation | test fails | P1 |
| SQLite/gold parity | Targeted analytics tests | pass on both | N/A (no query changes in P0) |

### P1 verification (observed)

| Deliverable | Command | Expected | Observed |
|---|---|---|---|
| Query rewrites (8) | `measure.sh --label p1-queries` | coverage<150, entities<200, snapshot<50 | 129 ms / 47 ms / 2 ms p95; series 156 ms |
| Read model (7) + endpoints | `measure.sh --label p1-final` | cached reads < 5 ms | overview 1.5, coverage 1.4, entities 1.5, series 1.5, snapshot 1.2, freshness 1.4, lake 1.1 ms p95 |
| In-process streaming pages (9) | Web suite + missing-DB tests | pages render without loopback | 158 Web tests pass incl. `MissingDatabasePagesTests`, HTTPS Chat/Data |
| Read-model cache tests | `FullyQualifiedName~WebReadModelTests` | cache/TTL/single-flight/invalidate | 6 pass |
| Invalidation on job end | `FullyQualifiedName~JobServiceTests` | callback fires once | pass |
| Incremental charts (10) | manual UI (Builder) | only dirty widget re-renders | implemented (dirty set, `setOption` replaceMerge, ≤500-pt downsample, ResizeObserver); manual UI check not run |
| Server-push job updates (11) | `JobServiceTests.Changed_RaisesForStartAndTerminal` + manual | circuit updates without polling | event test passes; manual circuit check not run |
| Async logging (12, partial) | `LoggingSetupTests` | files still receive records | pass (file targets wrapped in `AsyncTargetWrapper`) |
| DuckDB pool (12, deferred) | — | reuse read-only connections | implemented: `GoldConnectionPool` + `GoldFileStamp` invalidation; `GoldConnectionPoolTests` + `GoldAnalyticsTests.Pool_IsReusedAndRecreatedWhenTheGoldFileChanges` pass |
| Coverage gate | `bash scripts/verify.sh --enforce-coverage` | 100% lines / >=90% branches | 100% / 100%; 576 tests; `verify: ok` |
| Source-gen JSON + CSV streaming (13) | `FullyQualifiedName~CsvExportTests` | streamed CSV, source-gen metadata | 3 pass; `/api/series/export` streams; `ApiJsonContext` wired |
| Browser checks | `bash scripts/verify-ui.sh` | virtualization/push/charts pass | 3 Playwright tests pass, stable over 3 runs (Chromium 1255) |

## 7. Risks and mitigations

| Risk | Mitigation |
|---|---|
| In-process reads block the circuit | `WebReadModel` runs misses on a bounded executor; never call sync DB APIs in render code |
| Stale cache after a pipeline run | Invalidate on job completion and file mtime; 15-30 s TTL backstop |
| Cache stampede | `Lazy<Task<T>>` single-flight; bounded cache size; do not cache exceptions |
| Virtualize breaks table/CSS behavior | Fixed-height wrapper; `SpacerElement="tr"`; DevTools check |
| Lazy asset race in Builder | Deduping loader; await scripts before importing `dashboard.js`; surface a warning |
| Query rewrite changes results | Parity tests on SQLite and gold; preserve order/limit semantics |
| Loopback removal breaks a page test | Keep all `/api/*` endpoints and tests; change page internals only |
| Async logging loses shutdown logs | Flush on host stop; keep logging tests; roll out behind the existing factory |
| Perf harness diverges from real data | Document the synthetic seed and budgets; rerun on both SQLite and gold |

## 8. Out of scope

- Blazor WASM/Auto, React/Vue, or any UI framework migration.
- Node/esbuild/Vite or custom ECharts/Bootstrap builds.
- CDN-hosted assets.
- Auth, multi-tenancy, remote/multi-user deployment.
- ETL, entity resolution, unit normalization, aggregation, or chat/RAG semantic changes.
- Playwright/bUnit browser automation (decision 1a).
- Builder widget schema changes or non-additive API shape changes.

## 9. Open questions (recommended defaults)

1. Reads in-process vs loopback: default in-process `WebReadModel`; keep `/api/*`; keep Chat on
   `/api/chat`.
2. Cache staleness: default 15-30 s TTL + job/file invalidation.
3. Runner updates: default P0 optimized polling, P1 server push with polling fallback.
4. Series paging vs full payload: default virtualize first; add paging only if budgets fail.
5. Materialized snapshot: default no schema change; measure first.
6. `ResourcePreloader`: keep only if it does not preload lazy dashboard assets; otherwise
   remove/replace.
