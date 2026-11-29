# Plan — Commodity prices, energy inventories, and global economic calendar

Status: Slice 0 (PR #5) merged into `main` (`72b5e52`); commodity/inventory work landed
on `feat/commodities-inventories-calendar`. Baseline: build 0 warnings, coverage 100%
line/branch.

**Decision (post-approval, 2026-11-29):** Trading Economics is a paid API and will not be
used. Slice 4 (TE ingestion) and Slice 5's calendar surfaces (API/page/chat tool/table)
were removed from the branch. FRED and EIA keys are now configured, so the keyed
commodity/inventory paths are verified live instead.
Tier: **T2** (T3 for the WebReadModel single-flight fix, the SQLite CHECK migration, and
multi-provider dispatch).
Escalation trigger: the WebReadModel fix still fails under repeated/concurrent runs, the
SQLite table rebuild fails on an existing database, or the Trading Economics date-window
pagination cannot stay under its 1,000-row cap.

## Decisions (user-approved)

1. **Optional keyed sources.** DBnomics remains the no-key default. Trading Economics
   (TE) supplies the global calendar; FRED and EIA are optional free-key sources.
   Missing keys must skip those metrics, never fail the run.
2. **Full stack in one pass.** Schema, catalog, ingestion, SQLite + DuckDB gold for
   observations, calendar API, `/calendar` Blazor page, and a `get_calendar` chat tool.
3. **Calendar retention.** Default 2 years back and 90 days forward, all importance
   levels. Both windows are configurable; re-syncs are idempotent.
4. **Energy inventories first.** Eurostat EU oil stocks via DBnomics (no key) and EIA
   US weekly petroleum/gas storage via optional free key. Metals/grains are out of scope.
5. **Commodity prices.** All ~110 IMF PCPS commodities, monthly USD and index, plus
   FRED daily benchmarks for energy and gold. PCPS annual/quarterly are not duplicated.
6. **Read surfaces.** `/calendar` page and `get_calendar` chat tool; commodity and
   inventory series reuse the existing Data/Entities pages with an entity-type badge.

## Sources and coverage

| Source | Key | Data | Entity model | Frequency |
|---|---|---|---|---|
| DBnomics `IMF/PCPS` | none | ~110 commodity prices (`UNIT_MEASURE=USD`) and indices (`IX`), `FREQ=M`, `REF_AREA=W00` | `COMMODITY` dimension -> `COMM_<CODE>` | Monthly |
| DBnomics `Eurostat/nrg_stk_oilm` | none | Closing oil stocks on national territory: total, crude, products, gasoline, diesel, jet fuel | `geo` -> ISO3 | Monthly |
| DBnomics `Eurostat/nrg_stk_oem` | none | Emergency oil stocks in days equivalent | `geo` -> ISO3 | Monthly |
| FRED `/fred/series/observations` | `FRED_API_KEY` | Daily Brent, WTI, Henry Hub, Gulf gasoline, NY heating oil, gold | fixed commodity entity | Daily |
| EIA v2 `/v2/seriesid/...` | `EIA_API_KEY` | Weekly US crude, gasoline, distillate, SPR, Cushing stocks; Lower-48 gas storage | `USA` | Weekly |
| TE `/calendar/country/All/<from>/<to>` | `TRADING_ECONOMICS_API_KEY` | Global events with actual/previous/revised/consensus/TE forecast/importance | TE country name -> canonical entity | Event |

Attribution and terms go in `docs/DATA_SOURCES.md`. Keys are read only from environment
variables / user configuration and are never committed.

## Data model

- **Observations unchanged.** Commodity/inventory series use the existing
  `dbe_observations` path, so bronze/silver/gold, analytics, chat series tools, and lake
  parity keep working. Only `dbe_metrics` and `dbe_entities` vocabularies expand.
- **New SQLite table `dbe_economic_events`** (calendar is an operational store):
  `event_id` PK, `entity_id` FK, `source`, `source_event_id`, `event_name`, `category`,
  `release_ts` (UTC ISO-8601 with `Z`), `reference_label`, `reference_date`,
  `importance` 0-3 (0 = holiday/low), `actual_text/previous_text/revised_text/forecast_text/te_forecast_text`,
  parsed `*_val` REAL columns, `unit`, `currency`, `source_name`, `source_url`,
  `event_url`, `ticker`, `symbol`, `date_span`, `last_update`, `fetched_at`.
  `UNIQUE (source, source_event_id)`. Indexes on `(entity_id, release_ts)`,
  `(release_ts)`, `(importance, release_ts)`.
- **Calendar is SQLite-only.** It is deliberately not part of silver/gold reconciliation;
  SQLite is already required for vectors. Document this exception in `EXPLAINER.md`.
  Commodity/inventory observations still go to gold.
- **Vocabulary:** `entity_type` adds `commodity`; `category` adds `commodity`,
  `inventory`; `frequency` adds `Weekly`, `Daily`. DuckDB has no CHECK constraints, so
  only SQLite needs a migration.

## Deliverables

0. **Green CI baseline** — fix the red `main` from PR #4 before adding features.
   *Done when:* a deterministic regression test fails on the old code and passes on the
   fixed code, `bash scripts/verify.sh --enforce-coverage` is green, and the next `main`
   CI run succeeds.
1. **Schema and catalog foundation** — `metric_code` can select its entity dimension or
   a fixed entity, DBnomics filters are catalog-driven, and Daily/Weekly/commodity/
   inventory values are accepted by an existing SQLite database.
   *Done when:* old-schema migration test passes with observation IDs intact and new
   values insert successfully.
2. **Commodity catalog and ingestion** — 110 PCPS commodities as entities, USD and index
   metrics, six daily FRED benchmarks, DBnomics/FRED transforms.
   *Done when:* PCPS and FRED fixture rows land with correct dates/units and re-runs do
   not duplicate.
3. **Energy inventory catalog and ingestion** — seven Eurostat metrics and six EIA
   weekly metrics.
   *Done when:* EU and US fixtures land with the correct entity, frequency, and unit.
4. **Provider dispatch and missing-key behavior** — composite source, per-metric skip
   reason, doctor configuration report.
   *Done when:* `extract --metrics all --db` succeeds without keys, logs skipped keyed
   metrics, and writes no rows for them.
5. **Calendar ingestion** — TE client, value parser, country mapping, event store,
   `calendar sync|status|list`, 2y/90d defaults, idempotent revision updates.
   *Done when:* a fixture sync inserts events, a second sync updates actual/revised
   values without adding rows, and unknown countries are logged and skipped.
6. **Read surfaces** — `GET /api/calendar`, `/calendar` page, `get_calendar` chat tool,
   and a Runner job button.
   *Done when:* API and page render filtered events, chat answers a calendar question
   from tool output, and the job maps cancellation/errors correctly.
7. **Verification and documentation** — full build/test/format/coverage gate, scratch-db
   and lake UAT, source/usage/attribution docs, CHANGELOG.
   *Done when:* the verification ledger below holds observed output (or names the exact
   un-runnable check, e.g. no TE key or no Ollama).

## Target files

| Path | Change |
|---|---|
| `config/metrics.json` | Add ~21 metrics: 2 PCPS, 6 FRED daily, 7 Eurostat, 6 EIA, plus descriptions/synonyms and source keys. |
| `config/entities.json` | Add 110 `COMM_*` entities, IMF commodity aliases, and 37 Eurostat `geo` aliases. |
| `config/calendar.json` | New: TE country-name -> entity map, skip list, lookback/lookahead defaults. |
| `config/appsettings.json` | Non-secret defaults: provider base URLs and 730/90-day calendar windows. Keys stay in env/config only. |
| `sql/sqlite/schema.sql` | New CHECK values and `dbe_economic_events` + indexes. |
| `sql/duckdb/schema.sql` | Comment only; no CHECKs or event table (calendar stays in SQLite). |
| `src/EconData.Core/Configuration/MetricDefinition.cs` | `dimension_filters`, `entity_dimension`, `fixed_entity_code`, `entity_type` (country/commodity). |
| `src/EconData.Core/Configuration/MetricsCatalog.cs` | Validate filter/provider/entity combinations at load. |
| `src/EconData.Core/Configuration/CalendarConfig.cs` | New: load/validate the TE country map, skip list, and window defaults. |
| `src/EconData.Core/Configuration/AppConfig.cs` | Key/base-URL settings and calendar window defaults. |
| `src/EconData.Core/Extraction/DBnomicsExtractor.cs` | Build dimensions from the catalog; keep legacy behavior when filters are empty. |
| `src/EconData.Core/Extraction/FredExtractor.cs` | New: series observations JSON, retry/paging. |
| `src/EconData.Core/Extraction/EiaExtractor.cs` | New: v2 seriesid JSON. |
| `src/EconData.Core/Extraction/CompositeSeriesSource.cs` | New: dispatch by provider; `SourceUnavailableException` for missing keys/unknown providers. |
| `src/EconData.Core/Transform/PeriodParser.cs` | Return `Daily` for exact dates; add weekly period support if a provider emits it. |
| `src/EconData.Core/Transform/DataTransformer.cs` | Entity-dimension/fixed-entity selection; skip unknown commodity codes instead of registering them as countries. |
| `src/EconData.Core/Cli/PipelineRunner.cs` | Resolve sources per metric; record `Skipped` with the missing-key reason; keep all-skipped runs non-failing. |
| `src/EconData.Core/Data/SchemaInitializer.cs` | Independent additive migrations; rebuild `dbe_metrics`/`dbe_entities` when CHECK vocabularies are old. |
| `src/EconData.Web/Services/WebReadModel.cs` | Fix the stale in-flight task after a synchronous load; TTL expiry must always reload. |
| `tests/EconData.Web.Tests/WebReadModelTests.cs` | Deterministic TTL/single-flight/failure regression tests for the fix. |
| `tests/EconData.Web.Playwright/EconData.Web.Playwright.csproj` | Add `coverlet.collector` 6.0.4 so solution-wide `--collect` has no missing-collector warning. |
| `src/EconData.Core/Calendar/CalendarEventRecord.cs` | New: normalized calendar row. |
| `src/EconData.Core/Calendar/CalendarValueParser.cs` | New: text `178K`, `4.2%`, `C$-1.13B` -> REAL best-effort. |
| `src/EconData.Core/Calendar/CalendarCountryMap.cs` | New: TE name -> entity, skip list, unmatched reporting. |
| `src/EconData.Core/Calendar/TradingEconomicsCalendarSource.cs` | New: windowed fetch, 429/5xx retry, split window at 1,000 rows. |
| `src/EconData.Core/Calendar/EventStore.cs` | New: chunked idempotent SQLite upsert, status/list queries. |
| `src/EconData.Core/Calendar/CalendarSyncService.cs` | New: fetch -> map -> upsert; counters and pipeline-run audit row. |
| `src/EconData.Core/Calendar/CalendarService.cs` | New: read-only query/status over SQLite for API/chat. |
| `src/EconData.Core/Cli/CalendarCommands.cs` | New: `sync`, `status`, `list`, `--dry-run`. |
| `src/EconData.Cli/CliCommands.cs`, `Program.cs` | Register `calendar` command, usage, DI, schema init. |
| `src/EconData.Web/Program.cs` | Register composite sources/calendar services; `GET /api/calendar`. |
| `src/EconData.Web/Services/JobDtos.cs`, `PipelineJobExecutor.cs` | Add `CalendarSync` job. |
| `src/EconData.Web/Components/Pages/Calendar.razor` (+ CSS) | New page with date/country/importance/category filters and results table. |
| `src/EconData.Web/Components/Layout/NavMenu.razor` | Calendar nav entry. |
| `src/EconData.Core/Chat/ChatTools.cs`, `ChatToolValidator.cs`, `ChatOrchestrator.cs` | Add and execute `get_calendar`. |
| `src/EconData.Core/Catalog/Vectorizer.cs` | Entity wording covers commodities; no new document type. |
| `tests/EconData.Tests/*` | New source/calendar/migration/store tests; extend catalog, parser, transformer, pipeline, chat tests. |
| `tests/EconData.Web.Tests/*` | Calendar API/page/job tests. |
| `README.md`, `EXPLAINER.md`, `docs/DEV_GUIDE.md`, `CHANGELOG.md` | Sources, keys, commands, API, attribution. |
| `docs/DATA_SOURCES.md` | New: provider terms, attribution, refresh cadence, key setup. |

## Implementation order (test first)

### Slice 0 — Restore green CI (T3, prerequisite)

**Observed failure:** run
[46295217327](https://github.com/muhammadbadar1998/ECONDATA/actions/runs/46295217327)
on `main` failed at `Build, test, format`:

```text
EconData.Web.Tests.WebReadModelTests.ExpiresAfterTtl [FAIL]
Assert.NotSame() Failure: Values are the same instance
tests/EconData.Web.Tests/WebReadModelTests.cs:103
```

The run also logged `Unable to find a datacollector with friendly name 'XPlat Code Coverage'`
before the test failure; this comes from the new Playwright test project, which has no
`coverlet.collector` reference while `scripts/verify.sh` passes `--collect` solution-wide.

**Root cause (identified by code inspection of `WebReadModel.ReadAsync`):** the cache-miss
path calls `LoadAsync` while holding `_gate`, then stores the returned task in `_inflight`.
If the load completes synchronously (the `Task.Run` factory finishes before the first
`await`), `LoadAsync` removes the key from `_inflight` *before* `ReadAsync` adds it.
`ReadAsync` then stores a completed task that is never removed. After the TTL expires, the
cache entry is discarded, but `_inflight` still holds the completed task, so the next call
awaits that stale task and returns the original object without running the factory. The
test sees the same instance. This is a real cache bug (expired entries can be served
indefinitely after a fast load), not just a timing-sensitive test.

0.1 Add failing deterministic tests before touching production code:
   - A cache with a loader that completes synchronously returns distinct values after the
     TTL is advanced, and the loader is invoked twice.
   - Concurrent callers share a single in-flight load.
   - A throwing loader is not cached and clears its in-flight entry.
   Use an internal `SingleFlightCache`/test seam rather than relying on SQLite timing.
0.2 Fix `WebReadModel` so the in-flight task is registered before it can complete and a
    completed task is never left in `_inflight` (a lock-held `Lazy<Task<object>>`, or a
    `TaskCompletionSource` placeholder registered before starting the load; remove only the
    same instance). Preserve the generation check and exception-not-cached behavior.
0.3 Fix the coverage warning by adding `coverlet.collector` 6.0.4 to
    `tests/EconData.Web.Playwright/EconData.Web.Playwright.csproj` (matching the other test
    projects), or scope `--collect` in `scripts/verify.sh` if the browser project must stay
    uncovered. Prefer the package so the solution-wide command stays uniform.
0.4 Prove the regression: run the deterministic test from 0.1 against the old code (it must
    fail) and the fixed code (it must pass); repeat the original `ExpiresAfterTtl` test at
    least 20 times as a timing check; run the full Web test project and
    `bash scripts/verify.sh --enforce-coverage`; confirm the collector warning is gone.
0.5 Land the fix as a small `fix(web): ...` PR off `main` (recommended) so `main` is green
    before the feature branch is cut. If the fix is included in the feature branch, it must
    be the first commit and its verification evidence must be in the ledger.
0.6 Confirm the next `main` CI run (and the verification-ledger job that was skipped) is
    green with `gh run list --branch main --workflow ci --limit 1`; only then begin Slice 1.

### Pre-flight source probe

P0. Before committing config IDs, probe each live endpoint with a tiny limit and record
   the exact field names and availability in `.kilo/work/PROGRESS.md`:
   - DBnomics PCPS and the two Eurostat datasets (no key).
   - FRED observations for each daily series ID (key required).
   - EIA seriesid for each weekly series ID (key required).
   - TE calendar for a two-day window and its `/country` list (key required).
   Drop or replace any retired ID before writing tests. DBnomics probes are runnable
   without keys; keyed probes are named un-runnable when keys are absent.

### Slice 1 — Foundation and vocabulary

1. Add failing tests for:
   - `MetricDefinition` loading `dimension_filters`, `entity_dimension`, `fixed_entity_code`,
     and `entity_type`.
   - Loading an old SQLite schema, then `SchemaInitializer.Initialize` accepting
     `Daily`/`commodity` and preserving observation metric IDs.
   - `dbe_economic_events` uniqueness and indexes.
2. Extend `MetricDefinition`/`MetricsCatalog`; reject a metric that sets both a fixed
   entity and an entity dimension, an invalid `entity_type`, or filters for a provider
   without a source.
3. Extend the SQLite DDL. Implement the migration as the standard rebuild sequence
   (`PRAGMA foreign_keys=OFF`, create new table, copy, drop, rename, recreate indexes,
   restore pragma). Run both migrations independently; never early-return.
4. Add config data:
   - Generate `COMM_*` entities and aliases from the PCPS metadata; add fixed entities
     `COMM_BRENT`, `COMM_WTI`, `COMM_HENRY_HUB`, `COMM_US_GASOLINE`,
     `COMM_US_HEATING_OIL`, `COMM_GOLD`.
   - Add Eurostat `geo` aliases (`DE`->`DEU`, `EL`->`GRC`, `UK`->`GBR`,
     `EU27_2020`->`EUU`, etc.).
   - Add the TE country-name map and skip list to `config/calendar.json`; calendar
     mapping does not go through `dbe_entity_aliases`.
5. Add metrics with synthetic source keys (required by the `dbe_sources` natural key):
   - PCPS: `PCPS:USD`, `PCPS:IX`.
   - Eurostat: `nrg_stk_oilm:<stk_flow>:<siec>:THS_T`, `nrg_stk_oem:STK_EUE_DIR:NR`.
   - FRED/EIA: the provider series ID.
   - Eurostat filters: `freq=M`, `unit=THS_T`; closing-stock flows
     `STKCL_NAT` for total/crude/products/gasoline/diesel/jet (`O4000`, `O4100_TOT`,
     `O4600`, `O4652`, `O4671`, `O4661`); emergency days `STK_EUE_DIR`/`NR`.
   - EIA: `PET.WCESTUS1.W`, `PET.WGTSTUS1.W`, `PET.WDISTUS1.W`, `PET.WCSSTUS1.W`,
     `PET.W_EPC0_SAX_YCUOK_MBBL.W`, `NG.NW2_EPG0_SWO_R48_BCF.W`.
   - FRED: `DCOILBRENTEU`, `DCOILWTICO`, `DHHNGSP`, `DGASUSGULF`, `DHOILNYH`,
     `GOLDPMGBD228NLBM`. Probe each live and drop any discontinued ID to a follow-up.
6. Unit tests: catalog counts, source-key uniqueness, every alias resolves to a seeded
   entity, every IMF commodity code is seeded.

### Slice 2 — DBnomics commodities and inventories

7. Add failing tests for:
   - `DBnomicsExtractor` serializing catalog filters (PCPS and Eurostat shapes), while
     existing WB/OECD/IMF metrics produce their current filter.
   - `DataTransformer` using `COMMODITY`/`geo` and a fixed entity code; unknown
     commodity codes (`entity_type=commodity`) are skipped, never registered as countries.
   - `PeriodParser` exact dates returning `Daily`.
8. Implement the extractor/transformer/parser changes.
9. Live-probe the three endpoints with a small `limit`; confirm series names, units, and
   that PCPS monthly filters return ~110 series per metric.
10. Run `extract --metrics commodity_price_usd,commodity_price_index,eu_oil_stocks_total,eu_oil_emergency_stocks_days --db`
    against a scratch DB. Verify counts, date ranges, units, and a second run with zero
    duplicate growth.

### Slice 3 — Keyed providers and dispatch

11. Add failing tests for:
   - FRED JSON parsing/paging/error paths; EIA v2 parsing of `period/value`.
   - Composite dispatch by provider; unknown provider and missing key throw
     `SourceUnavailableException`.
   - `PipelineRunner` records `Skipped` with the reason and exits 0 when only optional
     metrics are unavailable; a mixed run still fails only on real errors.
   - `AppConfig` reads the keys/base URLs and defaults.
12. Implement `FredExtractor`, `EiaExtractor`, composite dispatch, AppConfig, CLI/Web
    DI, and doctor output ("configured / not configured" per provider).
13. UAT with keys if available: one daily FRED metric and one EIA metric land rows; with
    keys removed, the same command exits 0 and logs `skipped (FRED_API_KEY not configured)`.

### Slice 4 — Calendar ingestion

14. Add failing tests for:
   - `CalendarValueParser` (numeric passthrough, `K/M/B/T`, `%`, currency prefix,
     parenthesized negatives, empty text).
   - TE JSON parsing (actual/previous/revised/forecast/TE forecast, UTC dates,
     importance, missing actual); window splitting when a page hits 1,000 rows; retry
     on 429/5xx.
   - Country map: fixture of TE names maps to existing entities; unknown/skipped names
     are reported, not invented.
   - `EventStore` upsert: insert, update revision/actual, no duplicate on `(source,
     source_event_id)`, chunking over 900 parameters.
   - `CalendarSyncService` counters and audit row; dry-run writes nothing.
15. Implement the calendar source/parser/map/store/service.
16. Add `calendar sync|status|list` to CLI, with `--from`, `--to`, `--importance`,
    `--dry-run`, and a clear exit-2 message when the key is absent. Defaults come from
    `AppConfig` (730/90 days).
17. UAT: fixture/manual sync, re-sync, status/list; verify row counts and revision
    updates. Live TE sync requires a configured key; otherwise record it as un-runnable.

### Slice 5 — Read surfaces

18. Add `CalendarService` query tests: date range, entity, minimum importance, category
    text, limit clamp, ordering, empty result.
19. Add `GET /api/calendar` to `Program.cs`; add Web API tests for filters and validation.
20. Add `get_calendar` to `ChatTools`, validation, dispatch, and formatting; update the
    system prompt tool list and the "country" wording in series-tool descriptions. Test
    objective calendar questions and invalid arguments.
21. Add `Calendar.razor` with filters and a results table (event, country, importance,
    actual/previous/revised/consensus, unit, source link). Add the nav entry and a route
    smoke test that tolerates an empty database.
22. Add `CalendarSync` job type, executor mapping, cancellation, and a Runner button.
    Missing key surfaces as an inline job error, not a crash.
23. Update entity badge/wording so commodities are visible as `Type: commodity` in the
    Entities page and vector documents.

### Slice 6 — Verify and document

24. Add/extend tests until coverage is 100% line/branch for all touched projects.
25. Apply the Verification Protocol:
    - Tier 0: build, targeted filters, format, `git status`.
    - Tier 1 mutation checks for missing-key skip, dry-run no-write, event idempotency,
      and migration preserving IDs.
    - Tier 2 end-to-end for CLI commands, `/api/calendar`, page render, and lake writes.
    - Tier 3: every documented command/flag has been run or is covered by a test.
26. Update `README.md`, `EXPLAINER.md`, `docs/DEV_GUIDE.md`, `CHANGELOG.md`, and add
    `docs/DATA_SOURCES.md` with terms/attribution and key setup.
27. Update `.kilo/work/PROGRESS.md`, `ISSUES.md`, and `PLAN.md` with observed evidence,
    tier, commit SHA, and PR URL (only when commit/PR is requested).

## Definition of Done

- [ ] Slice 0 regression test is proven load-bearing (fails before the fix), and the
      latest `main` CI run plus the verification-ledger job are green.
- [ ] New SQLite schema migrates an existing database in place with metric IDs and
      observations intact; `check-db` passes on a scratch database.
- [ ] PCPS commodities, Eurostat oil stocks, FRED daily prices, and EIA weekly inventories
      land with correct entities, dates, frequencies, and units; re-runs do not duplicate.
- [ ] Missing FRED/EIA/TE keys produce skipped/keyed-error outcomes with actionable
      messages, never an unhandled failure.
- [ ] `calendar sync` is idempotent, updates revised/actual values, and `status`/`list`
      return observed counts; the `/calendar` page, `GET /api/calendar`, and `get_calendar`
      chat tool work against the same store.
- [ ] Build has 0 warnings, all test projects pass, format is clean, coverage is 100%
      line/branch for touched projects, and `git status` contains only intended files.
- [ ] README/EXPLAINER/DEV_GUIDE/CHANGELOG/DATA_SOURCES and `.kilo/work` documents hold
      observed evidence; unavailable checks are named un-runnable, never reported green.

## UAT commands

```bash
# Baseline and CI recovery (Slice 0)
dotnet build EconData.slnx
dotnet test EconData.slnx --filter "FullyQualifiedName~WebReadModelTests"
for i in {1..20}; do dotnet test EconData.slnx --filter "FullyQualifiedName~WebReadModelTests.ExpiresAfterTtl" || exit 1; done
bash scripts/verify.sh --enforce-coverage
gh run list --branch main --workflow ci --limit 1

# Full suites
dotnet test EconData.slnx --filter "FullyQualifiedName~EconData.Tests"
dotnet test EconData.slnx --filter "FullyQualifiedName~EconData.Web.Tests"
dotnet format EconData.slnx --verify-no-changes
python3 scripts/coverage.py --reports output/coverage --enforce

# Scratch schema + migration
dotnet run --project src/EconData.Cli -- init-db --db-path /tmp/kilo/econdata-uat.db
dotnet run --project src/EconData.Cli -- check-db --db-path /tmp/kilo/econdata-uat.db

# Open DBnomics data (no keys)
dotnet run --project src/EconData.Cli -- extract --metrics commodity_price_usd,commodity_price_index,eu_oil_stocks_total,eu_oil_emergency_stocks_days --db --db-path /tmp/kilo/econdata-uat.db

# Missing-key behavior (should exit 0, skip keyed metrics)
dotnet run --project src/EconData.Cli -- extract --metrics brent_crude_price_daily,us_crude_oil_stocks --db --db-path /tmp/kilo/econdata-uat.db

# Keyed sources (only when FRED_API_KEY / EIA_API_KEY are set)
FRED_API_KEY=... EIA_API_KEY=... dotnet run --project src/EconData.Cli -- extract --metrics brent_crude_price_daily,us_crude_oil_stocks --db --db-path /tmp/kilo/econdata-uat.db

# Calendar (only when TRADING_ECONOMICS_API_KEY is set)
TRADING_ECONOMICS_API_KEY=... dotnet run --project src/EconData.Cli -- calendar sync --from 2025-11-01 --to 2027-02-28 --db-path /tmp/kilo/econdata-uat.db
dotnet run --project src/EconData.Cli -- calendar status --db-path /tmp/kilo/econdata-uat.db
dotnet run --project src/EconData.Cli -- calendar list --from 2026-11-01 --to 2026-12-01 --importance 3 --limit 20 --db-path /tmp/kilo/econdata-uat.db

# Lake parity for a monthly commodity and a weekly inventory metric
dotnet run --project src/EconData.Cli -- extract --metrics commodity_price_usd,us_crude_oil_stocks --bronze --silver --gold
dotnet run --project src/EconData.Cli -- lake status
dotnet run --project src/EconData.Cli -- lake rebuild

# Web
dotnet run --project src/EconData.Web
curl "http://127.0.0.1:5000/api/calendar?from=2026-11-01&to=2026-12-01&importance=2"
# Open http://127.0.0.1:5000/calendar and exercise each filter.

# Chat (requires Ollama)
dotnet run --project src/EconData.Cli -- chat --question "What high-importance US releases are scheduled next week?"
```

## Verification ledger

| Deliverable | Command | Expected | Observed |
|---|---|---|---|
| D0 CI recovery | `dotnet test ... --filter "FullyQualifiedName~WebReadModelTests"` (20x) + `bash scripts/verify.sh --enforce-coverage` | regression fails before fix, passes after; no collector warning | build 0 warnings; 415 Core + 167 Web pass; `ExpiresAfterTtl` 20/20; mutation (old ordering) fails `ExpiredEntry_ReloadsWhenLoadCompletesSynchronously`/`FailedLoad_IsNotCached`; coverage 100%/100%; `verify: ok`; collector warning gone |
| D0 main CI | `gh run list --branch main --workflow ci --limit 1` | latest `main` run is success | success (run 46298326198, 1m59s) |
| D1 schema/migration | `dotnet test ... --filter "FullyQualifiedName~SchemaInitializerTests"` | old DB migrates, IDs intact | 6 passed (legacy rebuild idempotent, ids preserved, events unique/indexed); mutation (disable rebuild) fails; scratch `init-db`/`check-db` -> `integrity_check=ok; dbe_tables=16` |
| D1 catalog | `dotnet test ... --filter "FullyQualifiedName~MetricsCatalogTests\|FullyQualifiedName~EntitySeedTests"` | all metrics/aliases resolve | 21 passed; 47 metrics / 219 entities / 261 aliases; source keys unique; every alias and fixed entity resolves |
| D2 DBnomics | targeted extractor/transformer tests + live probe | filter shapes and rows correct | 29 tests pass; scratch DB: PCPS USD 82 series/32,440 obs/82 entities, index 110 series/43,656 obs, Eurostat total 37 series/4,892 obs (DEU monthly); 0 commodity codes registered as countries |
| D3 inventories | targeted Eurostat/EIA tests + extract | units/entities/frequencies correct | Eurostat live 37 series/4,892 obs; live EIA: 6 metrics, 1,925/1,925/1,925/1,925/1,181/882 weekly obs; live FRED: 5 daily metrics (8,476/8,590/5,737/8,417/7,982) |
| D4 keys | missing-key CLI UAT | exit 0, skipped reason, no rows | exit 0; WARN `FRED_API_KEY`/`EIA_API_KEY not set`; 0 observations stored |
| D5 calendar | parser/source/store/sync tests + `calendar sync` | idempotent, no duplicates, revisions update | Dropped: Trading Economics is paid; TE code/config/tests removed |
| D6 API/page/chat | Web tests + `curl /api/calendar` + page UAT | filters render, tool answers | Dropped with TE: `/api/calendar`, `/calendar`, `get_calendar`, and `dbe_economic_events` removed |
| D7 quality gate | build, all tests, format, coverage, `git status` | green, 100% line/branch, clean tree | build 0 warnings; all tests pass; Core/Cli/Web 100% lines+branches; `verify: ok` |
| D7 lake parity | `lake status`, `lake rebuild` | monthly/weekly partitions reconcile | monthly Eurostat: 4,892 -> silver 1/4,892 -> gold 4,892 -> rebuild 4,892; weekly EIA crude: 1,925 -> silver 1/1,925 -> gold 1,925 -> rebuild 1,925 |
| Live TE key check | `calendar sync` with key | events stored; if no key, named un-runnable | Not applicable: TE integration removed (paid API) |

## Risks and mitigations

- **Red `main` baseline.** The repo is already failing CI before this work. Land Slice 0
  first (or as the first commit) and re-check `main`; never report a pre-existing failure
  as a feature regression, and do not start the feature branch from an unverified tree.
- **Stale in-flight cache task.** `WebReadModel` can leave a completed task in `_inflight`
  after a synchronous load, serving expired data forever. Slice 0 fixes the registration
  order and adds a deterministic TTL regression test; do not treat the original test as
  merely flaky.
- **Coverage collector warning.** The Playwright project lacks `coverlet.collector`, so
  solution-wide `--collect` logs "Unable to find a datacollector". Add the package (or
  scope the collect command) and confirm the warning is gone in CI.
- **TE plan limits/history access.** Free/limited plans may cap historical calendar
  access or request volume. Sync is date-windowed, resumable, and upsert-only; failures
  leave existing data intact and report the window that failed.
- **TE 1,000-row cap.** When a window returns exactly 1,000 events, split it in half and
  retry; cap recursion depth and fail loudly if a single day still overflows.
- **Country-name drift.** TE uses display names, not ISO codes. The mapping file plus a
  fixture test catches drift; unmatched names are skipped with a count and sample list.
- **FRED/EIA series retirement.** IDs can change. A 404 marks only that metric failed;
  the fix is a config edit. Probe all IDs before committing the catalog.
- **PCPS unit semantics.** `UNIT_MEASURE=USD` does not carry the physical unit (barrel,
  tonne, ounce). Store USD and document the limitation; the index metric provides
  cross-commodity comparability. Per-commodity units are a follow-up.
- **SQLite migration.** Rebuilding `dbe_metrics`/`dbe_entities` in place is the riskiest
  change. Use the standard 12-step procedure, run it inside `SchemaInitializer`, test
  against a copy of an existing database, and recommend `backup --to` before UAT.
- **Event volume.** 2 years plus 90 days can be large. Chunked upserts and indexes keep
  SQLite responsive; `--from/--to` allow smaller initial loads.
- **Trigger payload size.** Batch event writes under the 900-parameter limit; long text
  values are stored as-is (no truncation).
- **Coverage gate.** 100% line/branch is enforced. New branches (missing key, 429,
  1,000-row split, empty actual, unknown country, dry-run, invalid args) each need tests.

## Out of scope

- Metals/grains inventories (CME COMEX, LME, USDA) and paid physical-stock feeds.
- Calendar events in bronze/silver/gold; calendar stays SQLite-only.
- Real-time streaming, websockets, or scheduled background sync; sync stays CLI/Web-job
  initiated.
- Sub-daily market data, futures curves, LME/CME price feeds.
- Per-commodity physical unit metadata and PCPS annual/quarterly duplicates.
- Consensus/forecast analytics or backtesting beyond storage/display.
- Event-to-observation metric joins beyond storing TE ticker/symbol fields.
- A dedicated commodities page or dashboard calendar widget.
- Local timezone conversion and internationalization.

## Open questions

None. TE/FRED/EIA keys are optional by design; unavailable keyed checks are named as
un-runnable rather than reported green.
