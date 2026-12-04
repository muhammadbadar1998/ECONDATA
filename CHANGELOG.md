# CHANGELOG

All notable changes to this project are documented here. Format loosely follows
[Keep a Changelog](https://keepachangelog.com/) and [Semantic Versioning](https://semver.org/).

## [Unreleased]

### Fixed
- **Chat composer typing.** The chat input uses native `<form>` submit with
  `@bind:event="oninput"`; removed the per-keystroke `@onkeypress` handler and the
  `ShouldRender` suppression that made the visible value lag one character behind.

### Added
- **Auditable chat tool calls.** Every objective answer reports the fixed tool it used —
  name, validated arguments, `ok`/`invalid`/`failed`, row count, and error.
  `POST /api/chat` returns `toolCalls`, `/chat` shows a collapsible **Query used** block,
  and the CLI adds `--show-tools` plus a REPL `tools` command.
- **Golden-answer chat evals.** `tests/EconData.Web.Tests/ChatEvals` seeds a pinned
  4-country x 4-metric x 5-year catalog through the real pipeline and runs the real chat
  stack (Ollama, `sqlite-vec`, RAG, orchestrator) over a random, category-stratified subset
  of 22 cases with deterministic numeric/phrase/order/tool/source assertions. Opt in with
  `ECONDATA_CHAT_EVALS=1`; reproduce with `ECONDATA_CHAT_EVAL_SEED`, run all with
  `ECONDATA_CHAT_EVAL_ALL=1`, and size the sample with `ECONDATA_CHAT_EVAL_SAMPLE`. The case,
  sampler, and assertion tests run in normal CI without Ollama.

### Changed
- **Go + HTMX migration.** The pipeline, CLI, analytics API, chat/RAG stack, jobs, and
  dashboard now run on Go 1.26 with `modernc.org/sqlite` + embedded sqlite-vec v0.1.9
  (no CGO), server-rendered Go templates, and HTMX 2.0.8. Response shapes, CSV bytes,
  vector encoding, job enums, and error statuses were checked against the retired .NET
  host and are covered by `testdata/goldens` plus Playwright smoke tests.
- **Coverage policy and shared limits.** `scripts/coverage-exclusions.txt` accepts only
  whole-file entries; `path:line` exclusions are rejected by `scripts/coverage.py`, and
  `CoveragePolicyTests` enforce existing literal paths plus justified
  `[ExcludeFromCodeCoverage]` attributes. Defensive diagnostics/job/layout branches now use
  tests or narrow seams, and duplicated `AppConfig`, chat, analytics, and SQLite timeout
  defaults are centralized.
- **CLI chat is tool-first.** `chat` now runs through `ChatOrchestrator` (intent-gated
  tools with a RAG fallback) instead of the RAG-only answerer; `--system` still applies to
  the subjective path. `--show-sources` still prints document keys and similarity.
### Removed
- **.NET/Blazor host.** Removed `src/`, `tests/`, `EconData.slnx`, `global.json`,
  `Directory.Build.props`, the vendored `native/sqlite-vec/` extension, and the
  .NET-only verification/coverage scripts. The three required CI check names are
  unchanged; the coverage gate is a documented ratchet at 65%.
- **DuckDB gold tier and serving-mode switch.** SQLite (`output/econdata.db`) is the only
  structured serving store. Removed `GoldTier`, `GoldRebuilder`, `GoldConnectionPool`,
  `AnalyticsConnection`, `DuckDbSchema`, `ImportSummary`, `ServingStore`, the
  `DuckDB.NET.Data.Full` dependency, `sql/duckdb/schema.sql`, `ECONDATA_SERVING_STORE`, the
  `lake init` / `lake build-gold` / `lake rebuild` / `lake import-from-sqlite` commands,
  the `--gold` extract/lake flag, and the Web rebuild job. Analytics, chat, the vectorizer,
  and the dashboard read SQLite; the lake is bronze/silver Parquet staging only.

### Migration
- Gold-only installs must repopulate SQLite (source data is re-fetchable from DBnomics):
  `init-db`, then `extract --metrics all --db`, then `doctor`. The old gold file is no
  longer read.

- **Honest correlation.** `CorrelationResult.Correlation` is now nullable. A cross-sectional
  Pearson coefficient is reported only when at least three deduped, non-aggregate, active
  entities share the period and both metrics have non-zero variance; otherwise the
  coefficient is `null` instead of a misleading `0`, `1`, or `±1`. Duplicate
  `(metric, entity, start_date)` rows collapse to the latest `end_date`.
- **One persistence kernel.** One chunked upsert (`BulkUpsert`), one registry row builder
  (`RegistryRows`), one code→id loader (`CodeMap`), and one derived-aggregation CTE
  (`AggregationSql`) serve SQLite. The SQLite N+1 aggregation is gone.
- **Analytics over one query layer.** `AnalyticsQueries.LatestSeries` is the single latest
  CTE (one row per series, raw preferred on ties). Growth, ranking, and correlation read
  `v_observations_all` and include derived aggregates; ranking filters inactive/aggregate/
  placeholder entities; freshness stays raw-only.
- **Schema v2 and config vocabularies.** `dbe_schema_meta` records `schema_version = 2`;
  `SchemaInitializer` backs up a v1 database to `<db>.pre-v2.bak`, rebuilds entities/metrics
  without vocabulary CHECKs in one transaction, verifies foreign keys, and is a no-op after.
  `entity_type`, `category`, and `frequency` are validated when the JSON catalogs load.
- **Typed coverage reader.** `CoverageReader` streams one series at a time from SQLite;
  vector documents no longer materialise every observation.
- **Direct page services.** Runner, Builder, and Chat render from in-process services
  (`WebDataClient`, `ChatAnswerService`); the scoped page `HttpClient` and `LoopbackPolicy`
  are gone. `AppPaths` resolves every host path once and a single `GoldTier` is shared.
- **Shared pipeline selection/status.** `PipelineSelection` and `PipelineStatus` define
  all-vs-list resolution and SUCCESS/PARTIAL/FAILED for both CLI and Web; CLI handlers live
  under `src/EconData.Cli/Commands/`.
- **Shared test support and hermetic outputs.** The Core and Web suites share one set of
  fakes/stubs (`tests/Shared/`), no longer clear global SQLite pools, and point hosts at
  temporary output/lake/log directories; `scripts/test-timing.py` summarizes TRX timings.
  `ECONDATA_LOG_DIR` can redirect the solution-wide log for isolated runs.
- **CI gates every PR.** One workflow (`.github/workflows/ci.yml`) runs the full suite as
  three required checks — `build & test (coverage)`, `verification ledger`, and
  `browser tests (playwright)` — and `main` is protected until they are green. The
  redundant `pr-check.yml` workflow is removed; coverage is uploaded as an artifact and
  printed to the job summary. See `docs/CI.md`.
- **Local config is gitignored.** `config/appsettings.json` may hold API keys and is no
  longer tracked; `config/appsettings.example.json` is the committed template. Copy it to
  `config/appsettings.json` to customize settings (compiled defaults apply otherwise).
- **UI responsiveness.** Dashboard Builder now lazy-loads GridStack/ECharts (they are no
  longer served on every page); the Runner updates from `JobService` change events instead
  of polling and renders only when status/log changes; large Data/Entities tables
  virtualize; Chat input and entity search are isolated/debounced; independent page
  sections load in parallel. Read-only pages read the database in-process with streamed
  rendering through a shared, single-flight cache that a completed job invalidates.
- **Faster analytics.** Coverage, entity, and filtered-snapshot queries use pre-aggregated
  CTEs and direct ranking; dashboard endpoints serve cached reads (~1–2 ms p95 on a
  million-observation database). Builder charts update incrementally (dirty widgets only,
  ≤500 display points, `ResizeObserver`). DuckDB gold reads reuse a bounded read-only
  connection pool that is recreated when the gold file changes.
- **Compression and logging noise.** Responses are Brotli/Gzip compressed; HTTP logging
  skips static assets and Runner job-poll routes; file logs are written asynchronously
  with files kept open.
- Migrated to **C# 15 / .NET 11** (`net11.0`, SDK `11.0.100`). Target framework,
  language version, nullable, and analyzer settings now live only in
  `Directory.Build.props`; Microsoft runtime packages are on 11.0.0.
- Hardened dashboard JS interop: script import/render failures surface as an inline
  warning instead of faulting the circuit (required by the .NET 11 `BL0016` analyzer).

### Added
- **Commodity prices and energy inventories.** 20 new metrics: IMF PCPS prices and
  indices for ~110 commodities, Eurostat EU oil stocks (total/crude/products/gasoline/
  diesel/jet and emergency days), five FRED daily benchmarks (Brent, WTI, Henry Hub,
  Gulf gasoline, NY heating oil), and six EIA weekly US inventories. Gold remains
  available through the monthly IMF PCPS price/index; FRED retired its daily LBMA gold
  series. New
  `commodity` entity type, `commodity`/`inventory` categories, `Weekly`/`Daily`
  frequencies, and catalog-driven `entity_dimension`/`fixed_entity_code`/
  `dimension_filters`. Existing SQLite databases migrate their vocabulary in place
  without changing ids.
- **Keyed sources.** `FRED_API_KEY` and `EIA_API_KEY` (or `EIA_API`) enable daily/weekly
  extraction; without a key those metrics are skipped with a warning and the run still
  succeeds. `CompositeSeriesSource` routes by provider. Keyed retry logs redact API keys.
- `docs/DATA_SOURCES.md` documents provider datasets, series ids, units, and keys.
- `GET /api/series/export` streams a series as CSV; API JSON uses source-generated
  metadata (`ApiJsonContext`).
- Browser test project `tests/EconData.Web.Playwright` + `scripts/verify-ui.sh` cover
  entity-list virtualization, push-driven Runner updates, and lazy/incremental Builder
  charts (opt-in; skipped unless `ECONDATA_UI_TESTS=1`).
- `scripts/perf/seed.py` + `scripts/perf/measure.sh`: a reproducible UI/API performance
  harness (≥1M synthetic observations, p50/p95 per endpoint, HTML bytes, dashboard-script
  count).
- **NLog** replaces Serilog. Every component appends to `logs/econdata.txt` in the
  solution root (day/size rolling) in addition to `output/logs/`; the CLI logs each
  command's success or exit code, the Web pipeline logs every HTTP request with status
  and latency, and every page logs operation failures.
- Coverage is enforced at **100% line / >=90% branch** in CI
  (`scripts/verify.sh --enforce-coverage`), with documented, line-level exclusions only
  for defensive branches that cannot be reached through the public API.
- A host-level `WebApplicationFactory` test proves strict `gold` without a gold file
  aborts startup through configuration overrides (no process environment mutation).
- Doctor now reports lake readiness via `GoldTier.IsReady`, fails 401/403/404 LLM probes,
  and warns on schema-only/empty gold instead of reporting it healthy.

### Removed
- Dropped seven redundant SQLite indexes whose columns duplicate UNIQUE-constraint
  prefixes, reducing write amplification on the observation upsert path; query plans and
  fresh/migrated schema parity tests are unchanged.
- Removed the unused `v_dated_execution_snapshot` view from both schemas; the remaining
  latest-per-series rule is guarded by a raw/derived tie equivalence test against
  `v_latest_metrics_snapshot`.

### Fixed
- CLI `Error`/`Fatal` logs go to stderr (INFO/WARN stay on stdout), and `extract` prints
  "Extraction complete" only when the run actually succeeded.
- Registry seeding reconciles aliases, aggregate memberships, and metric synonyms with the
  JSON catalogs: entries removed from config are deleted in the same transaction, while
  entities/metrics/sources stay append-only to protect observation foreign keys.
- A gold upsert failure after SQLite has committed is reported as
  `PartiallySucceeded`/`PARTIAL` with the SQLite row count and the gold error, instead of
  marking the metric completely failed.
- The dated log file rotates at 50 MB with five archives, and the async log queue is
  bounded at 10,000 entries (discarding overflow) instead of growing without limit.
- `doctor` compares gold observations with SQLite when the registry exists, warns on drift,
  and names the repair command (`lake rebuild` or `lake import-from-sqlite`).
- CLI commands validate their options before dispatch: unknown flags, missing values,
  repeated flags, and a bare `--` exit 2 without touching SQLite or the lake.
- Transform warns and counts when provider period/value arrays have different lengths;
  `RegisterUnknown` reuses an existing canonical entity instead of overwriting its curated
  name; alias lookup treats an absent registry schema as unresolved but propagates real
  SQLite failures instead of registering a phantom entity.
- Overview shows lake/freshness failures as explicit errors with Retry instead of
  "Loading..." / "No data"; Metrics, Runs, and Lake share a retryable error banner. Key
  search, chat, data, builder, and progress controls now have associated labels or ARIA
  values.
- Builder disposes a dashboard module that finishes importing after navigation and shows a
  **Retry dashboard scripts** action when the dashboard bundle is temporarily unavailable,
  instead of leaving the page stuck for the session.
- Runner refreshes are tokenised and cancelled on teardown, and the page no longer disposes
  its gate while a refresh is in flight, so navigating away mid-run does not raise
  disposed/disconnected errors.
- Dashboard layout saves now use a persisted revision with compare-and-swap: a stale tab
  receives a conflict and the file is left unchanged, and the Builder offers Reload latest
  or Overwrite this tab instead of silently clobbering the other tab.
- Entity auto-registration and observation upsert now share one SQLite transaction, so a
  failed observation write leaves no orphan entity rows. Gold rebuild/import removes stale
  stage files older than an hour, and `JsonDocument`/HTTP-handler lifetimes are bounded.
- CI jobs now have explicit timeouts, the Playwright cache key hashes the test project, the
  perf harness selects an ephemeral free port, and `verify.sh --uat` cleans its scratch
  directory; the Web test fixture also removes its temporary gold directory.
- Unfiltered `/api/snapshot` and `/api/entities` no longer scan the full observation set:
  on the 1M-row fixture cold snapshot p50 dropped from 1896.6 ms to 38.5 ms and filtered
  entity search from 35.1 ms to 1.4 ms, with identical output. Clients can send
  `Cache-Control: no-cache` to bypass the read cache, and `scripts/perf/measure.sh --cold`
  reports uncached timings for all analytics endpoints.
- Web startup resolves the metric catalog and entity seed before serving, so invalid/missing
  config fails fast, and an unknown `LOG_LEVEL` logs a warning and uses INFO instead of
  silently changing verbosity.
- `doctor` resolves config/schema/vector/lake paths from its explicit root (CLI `--root`
  or solution root) instead of the process CWD, and job log entries include exception
  detail for failed pipeline steps.
- `doctor` and `check-db` treat a dropped snapshot view as a blocker (not a warning), and
  HTTP errors are logged even for `/api/jobs` and static paths that are normally filtered.
- `VectorStore` validates 768-dimensional vectors before touching SQLite and wraps
  `sqlite-vec` load failures in `VectorStoreException` naming the resolved path and
  `ECONDATA_SQLITE_VEC_PATH`; `init-db`/`doctor` still continue with a warning.
- LLM requests now send a configurable `max_tokens` (`LLM_MAX_TOKENS`, default 1024) and
  retrieved context is capped by `RAG_CONTEXT_MAX_CHARS` (default 12000), so prompts and
  output cost are bounded.
- Embedding/LLM calls no longer retry caller cancellation; it propagates as
  `OperationCanceledException`. A wrong embedding dimension fails once with the model,
  expected/actual size, and `vectorize --reembed` remediation instead of three retries.
- Chat intent classification now rethrows caller cancellation and LLM connectivity failures
  instead of silently defaulting to a subjective answer, and tool dispatch propagates
  cancellation instead of reporting a tool failure.
- Vectorization now persists each successful embedding batch instead of waiting for the
  whole change set; a later batch failure keeps earlier paid embeddings and a retry only
  embeds the remainder.
- RAG retrieval has a configurable similarity floor (`RAG_MIN_SIMILARITY`, default `0.0`);
  below it, `RagAnswerer` returns its no-context answer without calling the LLM.
- `POST /api/jobs` now returns a resolvable `Location` (`/api/jobs/current`), read/export
  endpoints pass `RequestAborted` into the read model, and CSV export checks cancellation
  per row. The API source-gen context now covers correlation lists and log arrays.
- CSV exports quote fields containing CR/LF and neutralize formula-leading text
  (`=`, `+`, `-`, `@`) with a leading apostrophe, while numeric values stay numeric.
- Web job logs are no longer attributed to a finished job: `InMemoryLogSink.EndJob` clears
  the tag in the job's `finally`. `JobService` now disposes each job CTS, and
  `ApplicationStopping` cancels and awaits a running pipeline instead of letting it write
  during host teardown.
- Fresh SQLite schemas no longer carry vocabulary CHECK constraints that the v1→v2 migration
  dropped, so config-added values behave the same on new and migrated databases. `check-db`
  and `doctor` now fail on a stale `schema_version` or a missing required table/view instead
  of reporting a false green.
- The dashboard builder no longer silently overwrites a corrupt layout: invalid
  JSON/IO/validation is renamed to `.corrupt-<utc>.bak`, the page shows a warning, and
  autosave is paused until acknowledged. Removing the last widget is now saveable and
  reloads as the empty state.
- Entity membership references are validated on load: every aggregate and member must be
  a declared entity. Removed the stray `CL` from CPTPP (Chile is `CHL`, already present),
  so all 95 membership pairs now resolve instead of one being silently dropped.
- Catalog and entity seeds are validated on load. Metrics now reject duplicate or empty
  codes, unknown providers, missing `metric_name`/`dataset`/`indicator_code`/`unit`, and
  unparsable `unit_normalization`. Entities reject duplicate codes, duplicate aliases,
  aliases to unknown entities, empty alias fields, and unresolved memberships. Each error
  is an `InvalidDataException` naming the entry.
- `aggregation` is validated at load (`none`/`sum`/`mean`); an unknown value now fails
  with `InvalidDataException` instead of silently producing no derived rows. The DuckDB
  derived table gains the same `CHECK` as SQLite.
- `RAG_RECENT_POINTS` now controls CLI and Web vectorization, and
  `pipeline_settings.default_start_year`/`default_end_year` bound metrics that omit their
  own years. Removed the unused `include_forecasts` and `db_batch_size` keys.
- The CLI now handles Ctrl+C: a cancellation token is threaded through `extract`,
  `vectorize`, `chat`, and `lake` commands; cancellation returns exit code 130 and leaves
  atomic tier writes/rebuild stages cleanly unwound.
- `extract --dry-run` is rejected with exit code 2 and no side effects; preview mode is
  only implemented by `lake import-from-sqlite`.
- Bronze and silver Parquet partitions are written to a sibling temp file and atomically
  moved into place, so a crash, disk-full, or kill mid-write leaves the previous partition
  readable. `lake status` skips an unreadable partition with a warning that names the
  metric instead of failing the page.
- Gold rebuild validation now reads per-metric `COUNT(*)` back from the staged DuckDB
  file, so a gold-side dedupe or drop cannot pass on an attempted-row count. `lake
  import-from-sqlite` also compares per-table value checksums (observation and derived
  payloads) and leaves the live gold untouched on a mismatch.
- Multi-entity series now label derived rows with `source_kind = "derived"` (they
  previously reported every row as raw). Series and ranking ties now break on
  `entity_code`, `source_kind`, `end_date`, and `id`, so SQLite and DuckDB return the same
  order for equal values or same-date raw/derived rows.
- The Web read-through cache no longer serves pre-invalidation data to callers that start
  after `Invalidate`: in-flight loads are generation-tagged, so a pipeline-completion
  invalidation forces a fresh read while existing waiters still receive their result.
- Infinite and overflowing values are no longer persisted: `DataTransformer` rejects
  `Infinity`/`-Infinity`/`NaN` tokens and any value that overflows during unit
  normalization, counting them as skipped rows.
- Extraction HTTP calls now retry only transient failures (408/429/5xx, network/timeout,
  malformed JSON) and fail fast on other 4xx responses with a typed
  `HttpStatusException` carrying the status. `Retry-After` overrides backoff, caller
  cancellation is no longer retried, and DBnomics uses the shared `HttpJsonFetcher`.
- Chat no longer returns an unhandled 500 plain-text response when Ollama is down: the
  `/api/chat` endpoint maps both `LLMException` and `EmbeddingException` to a 503 JSON
  answer, and the chat page falls back gracefully on non-JSON failures instead of
  throwing a JSON parse error.
- The Data page (and every server-side page) no longer fails with "The SSL connection
  could not be established" when the app is served over HTTPS with an untrusted dev
  certificate or through a proxy: the internal loopback client bypasses the proxy and
  accepts the local certificate, while remote hosts still validate normally.
- Gold readiness now requires the schema *and* at least one observation. A schema-only,
  empty, zero-byte, or corrupt gold file is no longer selected by `auto`, accepted by
  strict `gold`, or used by the vectorizer.
- `extract --db` means SQLite only; `--gold` writes gold directly and no longer depends
  on `--silver`. Pipeline summaries report per-store upserts.
- `lake build-gold` and `lake rebuild` share a staged reconcile that prunes stale raw and
  derived rows, validates per-metric counts, and never replaces the live gold on failure.
- `lake import-from-sqlite` is a complete staged migration (aliases, memberships,
  synonyms, derived rows, active/parent flags, run history) and compares observation
  natural keys, not just counts.
- Vector orphan cleanup is skipped when coverage building is incomplete or gold is
  unready; the embedding model is part of the document hash and metadata.
- Year-over-year growth compares the same calendar period a year earlier, `periods` is
  honored, CAGR uses elapsed years, and undefined (zero-base/infinite) growth is omitted.
- Refused non-entity provider codes are dropped instead of being registered as countries.
- Gold stores `mean` (not `avg`) in `aggregation_method`, matching SQLite.
- Web jobs report failure for failed init/vectorize/rebuild and no-valid-metrics runs;
  cancellation is honored by rebuild; log lines are tagged per job.
- Analytics read-only connections no longer create a missing SQLite file; endpoints that
  need data return 503 when neither store is ready.
- Builder widget mapping and validation cover growth, ranking, correlation, and freshness;
  saves no longer fail on duplicate layout updates and concurrent edits are coalesced.
- DBnomics paging advances by the returned page length when `num_found` is absent, so
  large result sets are no longer truncated after the first page.
- Custom `--schema` paths resolve the DuckDB DDL next to the supplied file instead of
  looking in `/duckdb/schema.sql`; the CLI and Web job executor share one resolver.
- DuckDB positional rewriting handles parameter names that are prefixes of others and
  leaves string literals, quoted identifiers, comments, and `::` casts untouched.
- Silver row-count sidecars are read back correctly (camel-case key) and fall back to a
  scan when stale or corrupt, so `lake status` no longer decodes every partition.
- Data, Entities, Metrics, Runs, and Lake pages degrade to an inline warning instead of
  faulting when a fetch fails; the Data page no longer lets the placeholder selection
  submit an empty entity/metric, and Builder edits preserve growth widget configuration.

### Added
- Medallion ingestion: bronze (append-only raw Parquet), silver (typed Parquet, one
  partition per metric, overwritten per run) and gold (DuckDB `dbe_*` tables + views)
  under `output/lake/`. `extract` gains `--bronze`, `--silver`, `--gold`; `--db` still
  means "load to SQLite" and a run with no tier flags never touches the lake.
- `lake status`, `lake build-gold` and `lake rebuild` CLI commands; `lake build-gold`
  rebuilds the DuckDB gold tier from silver Parquet with no network access, and `lake
  rebuild` builds into a temporary file, validates, then swaps atomically.
- `lake init` (idempotent gold schema bootstrap) and `lake import-from-sqlite`
  (one-way backfill from an existing SQLite database using natural keys; `--dry-run`
  prints source counts and writes nothing; `--write-silver` also materialises silver
  partitions so `lake build-gold` can rebuild from them).
- `ECONDATA_SERVING_STORE` (`auto | gold | sqlite`) controls where structured analytics
  read from. `gold` fails fast when the gold database is missing; `sqlite` forces SQLite.
  Chat and the vector index always use SQLite.
- `GET /api/analytics/growth`, `/ranking`, `/correlation`, and `/freshness`.
- Data breadth: 17 new World Bank indicators (26 metrics total) and three aggregate
  groups (ASEAN, Mercosur, CPTPP) with memberships.
- `GET /api/lake/status` plus a **Lake** page, a Lake card on Overview, tier checkboxes
  on Runner, and a Tiers column on Runs.
- `doctor` reports a `lake` check (tier presence, gold readability). A missing lake is a
  warning, not a blocker.
- `AnalyticsService` and the vector catalog read the DuckDB gold tier once it exists,
  falling back to SQLite; public JSON shapes are unchanged.
- `ECONDATA_LAKE_DIR` (default `./output/lake`) configures the lake root.
- `sql/duckdb/schema.sql`: DuckDB DDL using sequences for surrogate ids and fully
  qualified view columns.

### Changed
- `dbe_pipeline_runs.tiers_written` records which tiers a run wrote (SQLite gains the
  column via an additive `ALTER TABLE` migration on existing databases).
- `doctor`'s `lake` check now also runs when the SQLite database is absent, so a
  lake-only deployment reports tier status instead of returning early.
- `backup --to <path>` CLI command: consistent `VACUUM INTO` snapshot that needs no
  external `sqlite3` binary.
- Derived aggregates layer: opt-in `aggregation` key (`sum`/`mean`, default `none`) in
  `config/metrics.json` drives computed aggregate rows in `dbe_derived_observations`,
  exposed through the unified `v_observations_all` view; `AnalyticsService` read paths
  now carry `source_kind` ("raw"/"derived") and separate derived counts in coverage.
  Aggregation failures are reported as `aggregate:<metric>` in `FailedMetrics`.
- `doctor` CLI command: read-only readiness check (runtime, config, DB presence,
  SQLite integrity, schema/view descriptor, sqlite-vec load, Ollama and LLM
  reachability). Exits non-zero only on blockers.
- `native/sqlite-vec/linux-x64/vec0.so` (sqlite-vec v0.1.9) so the vector layer
  runs on Linux without manual setup.
- `PipelineSummary.FailedMetrics` and run status `PARTIAL`/`FAILED` so a run with
  failed metrics is no longer recorded as `SUCCESS`; CLI exits 1 and the Web job
  fails.

### Fixed
- Analytics SQL now runs on DuckDB as well as SQLite: freshness computes the lag in C#
  (DuckDB rejects `strftime` on VARCHAR dates), and correlation no longer binds the same
  period placeholder twice.
- `lake import-from-sqlite` selects real columns and remaps SQLite surrogate ids through
  natural keys (metric/entity/source); it no longer copies ids or fabricates derived rows.

### Changed
- A run that extracts no valid metrics is now recorded as `FAILED` (not `SUCCESS`) with
  `metrics_extracted = 0`; the Web job filters unknown metric codes like the CLI and
  surfaces "No valid metrics requested" instead of a bogus success.
- `v_latest_metrics_snapshot` no longer coerces missing values to `0`; views are
  dropped and recreated on `init-db` so existing databases pick up the change.
- Database verification (`check-db`, the Web `Check` job, and `doctor`) is now
  read-only: it no longer creates a missing database or switches its journal
  mode, and a missing or corrupt database is reported as a failure instead of
  success.

## [2.1.0] — 2026-10 — Web UI (W1–W5)

### Added
- `src/EconData.Web`: localhost-only Blazor Server app with Overview, Runner, Data,
  Metrics, Entities, Runs, and Builder pages plus a Minimal API.
- `JobService`/`PipelineJobExecutor`: single-concurrency pipeline jobs with live
  progress, bounded in-memory log tail, cooperative cancel, and run history.
- Optional `IProgress<PipelineProgress>` / `IProgress<VectorizeProgress>` hooks on
  `PipelineRunner` and `Vectorizer`; per-batch embedding progress via
  `IEmbedder.BatchSize`.
- Analytics JSON endpoints (`/api/overview`, `coverage`, `series`, `snapshot`,
  `entities`, `runs`) and `/api/catalog/metrics`.
- Dashboard builder: GridStack 14 + ECharts 6 widgets (series/coverage/snapshot/runs),
  drag/resize/add/edit/remove, layout persistence at `output/dashboards.json`
  through `GET|PUT /api/dashboard/layout`.
- Vendored Bootstrap/ECharts/GridStack assets under `wwwroot/vendor/` for offline use.
- `tests/EconData.Web.Tests` (API, job service, layout store) and Core progress tests.
- `docs/DEV_GUIDE.md` expanded with Web architecture, builder contract, asset
  refresh, and troubleshooting.

### Fixed
- `SqliteConnectionFactory.Open` now resets `PRAGMA query_only = OFF`, so a pooled
  connection previously used by analytics read-only queries can still be used by
  pipeline writes (fixed "attempt to write a readonly database" on `/runner`).

### Verification
- `dotnet build` 0 warnings; **135 tests** green (112 Core + 23 Web);
  `dotnet format --verify-no-changes` clean.
- Live smoke: all pages return 200, catalog/jobs/layout endpoints respond, a Check
  job completes, and layout GET/PUT round-trips.

## [2.0.0] — 2026-10 — Migrated to C#/.NET 10 + SQLite

### Changed (platform)
- Rewrote the pipeline in **C# / .NET 10**; removed the Python implementation
  (`src/*.py`, `tests/*.py`, `requirements.txt`, `pyproject.toml`, `.venv`,
  pytest/ruff caches).
- Replaced **Supabase/PostgreSQL (+ pgvector)** with a local **SQLite** database and
  the **sqlite-vec** extension (`native/sqlite-vec`, pinned v0.1.9). Postgres
  `SERIAL` → `INTEGER PRIMARY KEY AUTOINCREMENT`, `TIMESTAMPTZ` → ISO-8601 `TEXT`,
  `JSONB`/`TEXT[]` → `TEXT`; the `DISTINCT ON`/`array_agg` coverage query was
  rewritten in C#.
- Configuration is now `config/appsettings.json` + environment variables (no
  `config/.env`); the SQLite file path replaces the connection string.
- Logging moved to **Serilog** (console + date-stamped + size-bounded rolling files).
- Integration tests are hermetic: a temporary SQLite file, including a real
  sqlite-vec kNN round-trip (no Docker/Supabase/Ollama).

### Added
- `.NET` solution `EconData.slnx` (`EconData.Core`, `EconData.Cli`, `EconData.Tests`),
  `Directory.Build.props` (nullable, analyzers, warnings-as-errors), `global.json`.
- New CLI: `init-db`, `check-db`, `extract --metrics all|a,b --db`,
  `vectorize [--reembed]`, `chat [--question Q --k N --show-sources --system FILE]`.
- `native/sqlite-vec/` (vendored loadable extension + README/VERSION).

### Kept
- `config/metrics.json` reused unchanged; canonical entities/aliases exported once
  to `config/entities.json`.
- Doc types (`metric`/`entity`/`entity_metric`), hash-diff vectorization with orphan
  cleanup, and the read-only grounded RAG chat with `doc_key` citations.

### Verification
- `dotnet build`, `dotnet test` (**104 tests**), `dotnet format --verify-no-changes` clean.
- Real run into SQLite: **75,327** observations across 9 metrics (idempotent re-run);
  `vectorize` produced **1,892** documents (idempotent re-run); `chat` answered with a
  `doc_key` citation.

## [0.1.0] — 2026-09

### Added (chatbot — vector RAG)
- `src/llm.py`: `LLMClient` — provider-agnostic chat completions over the
  OpenAI wire format (plain `requests`, no new dependency). Configured by
  `LLM_BASE_URL` / `LLM_API_KEY` / `LLM_MODEL` / `LLM_TIMEOUT` /
  `LLM_TEMPERATURE`; the `Authorization` header is sent only when a key is
  set. Retries transient failures with `2 ** attempt` backoff, returns
  `choices[0].message` (so `tool_calls` is reachable later), and raises
  `LLMError` with an actionable message for 401/404/connection/empty-choice
  failures. Import-safe: no network I/O until a method is called.
- `src/rag.py`: `RagAnswerer` — `retrieve` / `build_messages` / `answer`, kept
  separate so the prompt and retrieval are testable without an LLM. A
  system prompt restricts the model to the retrieved context, forbids invented
  numbers, requires `doc_key` citations, and tells it to decline when the
  context is insufficient. Empty retrieval short-circuits with a canned
  "no data" answer and no LLM call. Read-only; history is in-memory and capped.
- `src/chat.py`: CLI REPL (`python -m src.chat`) with `--k`, `--show-sources`,
  `--system FILE`, and a non-interactive `--question`. Commands: `help`,
  `sources`, `reset`, `exit`/`quit`. Startup preflight checks the embedding and
  chat backends and exits non-zero with an actionable message; per-turn failures
  print one line (no traceback) and the loop continues.
- `src/config.py`: lazy resolvers `get_llm_base_url`, `get_llm_api_key`,
  `get_llm_model`, `get_llm_timeout`, `get_llm_temperature`, `get_rag_top_k`,
  `get_rag_recent_points`. Functions, not module-level reads, so importing
  `src.config` stays side-effect free.
- `config/.env.example`: documented the `LLM_*` / `RAG_*` variables with
  local-Ollama defaults and the `ollama pull <chat-model>` prerequisite.
- `docs/DEV_GUIDE.md`: "Chatbot (vector RAG)" section (prerequisites, env
  table, commands, scope limits, troubleshooting). `README.md`: quickstart.

### Changed (vector catalog)
- `entity_metric` documents are now **value-enriched**: `_fetch_entity_metric_coverage`
  returns the latest value/year, the min and max value with their years, and the
  `RAG_RECENT_POINTS` (default 5) most recent `year=value` pairs (newest first),
  computed with CTEs (`DISTINCT ON` for latest, ordered `array_agg` for
  min/max, `ROW_NUMBER` for recent). The same fields are mirrored into
  `metadata` (JSONB — no DDL change) so a RAG answer can quote a number.
- Number rendering moved to `_format_value` (thousands separators for large
  magnitudes, fixed two decimals, `%` suffix for percentage units). Formatting
  is deterministic because `doc_hash` is the SHA-256 of the content: one
  re-embed of the 1,803 `entity_metric` docs was required, row counts are
  unchanged (9 metric / 80 entity / 1,803 entity_metric), and an immediate
  re-run reports `embedded=0`.

### Removed (debloat — ETL-only)
- **Streamlit dashboard**: deleted `dashboard.py`, `src/dashboard_data.py`,
  `src/dashboard_theme.py`, `.streamlit/`, `dashboard/` directory, and
  `tests/test_dashboard_counts.py`, `tests/test_dashboard_db_integration.py`,
  `tests/test_dashboard_theme.py`.
- **Airflow orchestration**: deleted the `airflow/` directory (DAG + compose).
  Scheduling is now manual/cron; no orchestration stack maintained.
- **Docker deployment**: deleted `Dockerfile`, `docker-compose.yml`, `.dockerignore`.
- **Dead modules**: deleted `src/config_loader.py`, `src/storage.py`,
  `src/tasks/__init__.py`.
- **Dead methods**: removed `DBnomicsExtractor.fetch_countries_metadata` and
  `DataTransformer.transform_countries_catalog` (no surviving callers).
- **Duplicate env template**: deleted `config/SUPABASE.env.example`
  (merged into `config/.env.example`).
- **Schema**: dropped `v_latest_country_snapshot` view (hardcoded to 7 metrics,
  `COALESCE(...,0)` conflated zero with missing data). Use
  `v_latest_metrics_snapshot` + `dbe_embeddings` instead.

### Fixed
- **Import-time crash** in `src/config.py`: `DEFAULT_DB_CONNECTION_STRING` was a
  module-level call to `get_supabase_connection_string()`, which raised
  `ValueError` when Supabase credentials were absent — breaking imports of the
  entire `src` package and all tests. Replaced with lazy
  `get_default_db_connection_string()`; `src/db.py`, `src/db_loader.py`, and
  `src/main.py` now resolve the string on first use.

### Added (vector catalog)
- `src/embeddings.py`: `OllamaEmbedder` — HTTP client for
  `nomic-embed-text` (768-dim) with batching, dimension validation, retries.
- `src/vectorizer.py`: `Vectorizer` — builds catalog/series documents,
  embeds changed/orphan docs, deletes stale rows, and exposes `search_documents`
  (cosine similarity against `dbe_embeddings`).
- SQL: `vector` extension, `dbe_embeddings(doc_key, doc_type, content, doc_hash,
  metadata, embedding vector(768), embedding_model, updated_at)`, and an HNSW
  cosine index.
- CLI: `python -m src.main --vectorize` and `--reembed`.

### Added (Ollama runtime)
- Installed Ollama binary service on the host and pulled `nomic-embed-text`.
- Added `ollama>=0.3.0` Python SDK to `requirements.txt` (documents the
  runtime; the embedder also works via raw `requests` as a fallback).
- Fixed `OllamaEmbedder.verify_connectivity` false-negative (model names
  returned by `/api/tags` carry a `:latest` suffix).

### Changed
- `requirements.txt`: removed `streamlit`, `plotly`; documented Ollama as an
  external service (uses `requests`).
- `README.md`, `EXPLAINER.md`, `docs/DEPLOY.md`: updated for ETL-only posture.

