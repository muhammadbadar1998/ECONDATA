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

## Commodities/inventories/calendar — Slice 1 foundation (complete locally)

Plan: `.kilo/plans/1795976866433-commodities-inventories-calendar-plan.md`.
Branch: `feat/commodities-inventories-calendar` (from `main` @ `72b5e52`).

- `MetricDefinition`: `entity_dimension`, `fixed_entity_code`, `entity_type`,
  `dimension_filters`; `MetricsCatalog` rejects invalid entity_type, fixed+dimension
  conflicts, and dimension filters on FRED/EIA series sources.
- SQLite: entity vocabulary adds `commodity`; metric vocabulary adds `commodity`/
  `inventory` categories and `Weekly`/`Daily` frequencies; new `dbe_economic_events`
  table with `(source, source_event_id)` uniqueness and three indexes.
- `SchemaInitializer` now rebuilds legacy `dbe_entities`/`dbe_metrics` (foreign-keys-off,
  id-preserving) before the DDL script, dropping dependent views first; tiers_written is
  migrated independently.
- Config: 111 IMF PCPS commodity entities + 6 FRED benchmark commodities + 23 Eurostat
  countries, 148 aliases, 21 metrics; new `config/calendar.json` (TE country map, skip list,
  730/90-day windows).
- Evidence (observed): build 0 warnings; 425 Core + 167 Web tests pass;
  `verify.sh --enforce-coverage` -> 100.0% lines and branches, `verify: ok`;
  mutation (disable metrics rebuild) fails `Initialize_MigratesLegacyVocabularyAndPreservesIds`;
  scratch `init-db`/`check-db` -> integrity ok, 16 dbe tables.
- Next: Slice 2 (DBnomics commodities/inventories extraction).

## Commodities/inventories/calendar — Slice 2 extraction (complete locally)

- `DBnomicsExtractor` uses catalog `dimension_filters` when present, else the legacy
  provider indicator key; tests assert both request shapes.
- `DataTransformer` selects entities by `entity_dimension`, honours `fixed_entity_code`,
  and skips unknown commodity codes without registering them as countries.
- `PeriodParser` reports exact dates as `Daily`.
- End-to-end scratch DB (`/tmp/kilo/slice2.db`): PCPS USD 82 series/32,440 obs/82 entities;
  PCPS index 110 series/43,656 obs; Eurostat total 37 series/4,892 obs (DEU monthly values);
  0 commodity codes registered as countries.
- Evidence: `verify.sh --enforce-coverage` -> 100% line/branch, `verify: ok`.
- Next: Slice 3 (FRED/EIA extractors, composite dispatch, missing-key skip).

## Commodities/inventories/calendar — Slice 3 keyed sources (complete locally)

- `FredExtractor` (daily, `/fred/series/observations`) and `EiaExtractor` (v2
  `/v2/seriesid/...`) implement `ISeriesSource`, share an internal retrying
  `HttpJsonFetcher`, and skip with a warning when the key is absent.
- `CompositeSeriesSource` routes by catalog provider (FRED/EIA/else DBnomics); CLI and Web
  wiring switched to it. `AppConfig` exposes `FRED_API_KEY`/`EIA_API_KEY`.
- `PeriodParser` adds ISO weekly (`YYYY-Www`) with `ISOWeek.GetWeeksInYear` validation.
- Evidence: `verify.sh --enforce-coverage` -> 100% line/branch, `verify: ok`;
  missing-key CLI UAT exit 0 with warnings and 0 observations.
- Live FRED/EIA extraction un-runnable (no keys in environment); parsers tested with canned
  payloads (missing values, `.` marker, weekly dates).
- Next: Slice 4 (Trading Economics calendar ingestion).

## Commodities/inventories/calendar — Slice 4 calendar ingestion (complete locally)

- `CalendarConfig` (country map/skip/windows), `TradingEconomicsParser`,
  `TradingEconomicsCalendarSource` (keyed, skips without key), `EconomicEventStore`
  (upsert on `(source, source_event_id)`, skips unseeded entities), `CalendarSyncService`
  (30-day chunks, country mapping).
- CLI `calendar sync [--from] [--to]` seeds entities, initializes the schema, and reports
  fetched/mapped/stored/skipped; `TRADING_ECONOMICS_API_KEY` via `AppConfig`; `--from` flag
  registered in the doc guard.
- Evidence: 14 calendar tests pass; `verify.sh --enforce-coverage` -> 100% line/branch,
  `verify: ok`; scratch CLI no-key run exit 0, `fetched=0 stored=0`, 0 event rows.
- Live Trading Economics sync un-runnable (no key); parser/store/sync covered with fixtures.
- Next: Slice 5 (calendar API, page, chat tool, runner job).

## Commodities/inventories/calendar — Slice 5 read surfaces (complete locally)

- `EconomicEventStore` implements `IEconomicCalendarReader` with window/entity/category/
  importance/limit filtering; `WebReadModel.GetCalendarAsync` caches it; `/api/calendar`
  validates the window and clamps the limit.
- `Calendar.razor` page with from/to/entity/category/min-importance filters and a nav link;
  `get_calendar` chat tool wired through `ChatTools`, `ChatOrchestrator`, and Web DI.
- Evidence: `verify.sh --enforce-coverage` -> 465 Core + Web tests, 100% line/branch,
  `verify: ok`. Live UAT on a scratch host: `/api/calendar` returned the seeded CPI event,
  inverted window -> 400, `/calendar` -> 200.
- Browser interaction for the page remains Playwright-opt-in (not run here).
- Next: Slice 6 (docs, CHANGELOG, final gate).

## Commodities/inventories/calendar — Slice 6 docs + final gate (complete locally)

- README (features, quick start, lake note, Web UI, API, configuration, tests, links),
  `EXPLAINER.md` (catalog entity selection + keyed sources + calendar module),
  `docs/DEV_GUIDE.md` (calendar commands/config/section), new `docs/DATA_SOURCES.md`,
  and `CHANGELOG.md` updated.
- Final gate: `verify.sh --enforce-coverage` -> 465 Core + 167 Web tests, Core/Cli/Web
  100% lines and branches, `verify: ok`.
- Lake parity (monthly): Eurostat total -> 4,892 obs; silver 1 partition/4,892 rows;
  gold 4,892; `lake rebuild` reconciled 4,892. Weekly parity un-runnable (no EIA key).
- Live Trading Economics sync un-runnable (no key); the no-key path is verified.

## Commodities/inventories — calendar dropped; live keyed verification (2026-11-29)

- User decision: Trading Economics is paid and will not be used. Removed Slice 4 (TE
  config/parser/source/store/sync, `calendar sync`) and the Slice 5 calendar surfaces
  (`dbe_economic_events`, `IEconomicCalendarReader`, `/api/calendar`, `/calendar`,
  `get_calendar`), plus their tests/config/docs.
- Removed the invalid daily gold metric (`GOLDPMGBD228NLBM` -> HTTP 400; FRED retired the
  LBMA series). Gold stays available via monthly IMF PCPS. Totals: 46 metrics, 218
  entities.
- `AppConfig` reads `EIA_API_KEY` or `EIA_API`; `config/appsettings.json` now holds the
  user's `FRED_API_KEY`/`EIA_API` (kept uncommitted).
- Security: `HttpJsonFetcher` redacts `api_key`/`apikey`/`c` query values in retry logs;
  the leaked key was scrubbed from local logs. Rotate the FRED key because it appeared in
  an earlier log/tool output.
- Live FRED/EIA extraction: 11 metrics, 48,965 observations, exit 0 (Brent 91.8 on
  2026-11-24; US crude 418,906 MBBL on 2026-11-20); no key in logs.
- Weekly lake parity: EIA crude 1,925 -> silver 1 partition/1,925 -> gold 1,925 ->
  rebuild 1,925.
- Gate: build 0 warnings; full suite green; Core/Cli/Web 100% lines and branches;
  `verify: ok`.

## History

- Close all open issues + enforce coverage (complete).
- Sprint 3 close-out and verification hardening (complete; CI green).
