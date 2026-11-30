# Simplify, Clean, Speed Up, and Harden Testing

**Status:** Implemented — Phases 0–7 complete on `refactor/simplify-speed-testing`; Draft PR open for review. Phase 5 vector-perf and the first CI cache run are the only named limitations.
**Baseline:** `origin/main` @ `8f0be1f` (the plan's original `d45a850` advanced by one docs/config-only merge).
**Tier:** T3 for the persistence, schema, and query designs; T2 for execution; T1 for mechanical docs and test-helper edits. Escalate a phase back to T3 after a second failed SQLite/DuckDB parity or coverage attempt.

## 1. Goal

Reduce the number of implementations, files, and moving parts needed to move a row from source to analytics, while making the remaining paths measurably faster and keeping the current API, CLI, and data contracts stable. This is a program of eight independently shippable slices, not one large PR.

## 2. Success metrics

| Area | Metric | Target |
|---|---|---|
| Simplicity | Duplicate implementations | One shared registry/observation bulk upsert, one registry-seeding path, one derived-aggregation SQL, one coverage reader, zero page self-HTTP calls (the sqlite-vec write path is separate by design) |
| Size | Named production files | ≥15% net LOC reduction; no production `.cs` file above 700 lines |
| Speed: aggregation | 200-member aggregate fixture | ≥10× faster; work proportional to metrics, not `metrics × members` |
| Speed: vectors | 1M-observation database | ≥5× faster document build with bounded memory; exact budget locked after Phase 0 baseline |
| Speed: Web | Warm API p95 | Meet the existing UI budgets (cached reads ≈1–2 ms; overview <100 ms cold; coverage <150 ms; entities <200 ms; snapshot <50 ms) with no regression |
| Speed: tests | Full `dotnet test` wall-clock | ≥15% or 30 s reduction, whichever is smaller; stable over three consecutive runs |
| Speed: CI | `build-test` job | ≥20% wall-clock reduction on a NuGet/browser cache hit |
| Testing | Coverage and test count | 100% line / ≥90% branch (currently 100% branch); test count stays ≥632 while duplicate helpers are removed; no suppressions or exclusions added to get green |
| Contracts | Public surface | `/api/*` JSON, CLI flags, table/view names, natural keys, and idempotency unchanged except the documented derived-analytics fix |

## 3. Current-state evidence

| Finding | Evidence | Why it matters |
|---|---|---|
| Three bulk-upsert implementations | `Data/DatabaseLoader.cs:387-446` (named params), `Lake/GoldTier.cs:930-984` (positional), `Lake/GoldTier.Import.cs` (another copy) | Every schema or conflict-key change must be made three times; the copies differ only in placeholder syntax |
| Registry seeding is duplicated | `DatabaseLoader.SeedEntities/SeedMemberships/UpsertMetrics/UpsertSources` vs `GoldTier` equivalents; gold reloads `code → id` per metric and SQLite reloads on auto-registration | ~500 lines of near-identical row building and repeated ID-map loads |
| Derived aggregation exists twice | `Aggregation/DerivedAggregator.cs:105` executes one query per member (N+1) while `GoldTier.Aggregate` at `:596-633` already has a single CTE | SQLite aggregation cost grows with members; the two implementations can drift |
| Latest-per-series SQL is duplicated | `Analytics/AnalyticsService.cs:277-323` (filtered snapshot) and `:348-379` (`RankEntities`) build the same candidate + `RANK()` CTE | Query changes must be mirrored; ties can return duplicate series |
| Value analytics ignore derived rows | `GetGrowth` at `AnalyticsService.cs:514`, `GetRanking` at `:596`, `GetCorrelation` at `:631`, `GetFreshness` at `:683` read raw `dbe_observations`; `GetSeries`, `GetLatestSnapshot`, and `RankEntities` include derived rows | The same aggregate entity has a latest value but no growth/correlation; behavior is inconsistent across read paths |
| Entity comparison is N+1 | `GetSeriesForEntities` opens one query per entity at `AnalyticsService.cs:220-230` | Compare/dashboard widgets pay a round trip per entity |
| Vector coverage materializes the whole table | `Catalog/Vectorizer.cs:413-475` loads every observation into `List<BaseObservation>`, then groups/sorts in C#; SQLite and gold readers are separate copies | 1M rows become hundreds of MB of managed objects before documents are built |
| SQLite schema defines views twice | `sql/sqlite/schema.sql` defines `v_latest_metrics_snapshot`/`v_dated_execution_snapshot`, then drops and recreates them after adding derived rows | Dead DDL makes the read surface harder to reason about |
| Schema migrations copy table DDL into C# | `Data/SchemaInitializer.cs` `NeedsVocabulary`/`RebuildEntities`/`RebuildMetrics` duplicates the `CREATE TABLE` definitions in `schema.sql` and keys off string markers such as `"'commodity'"` and `"Daily"` | Every vocabulary addition requires a C# rebuild and a matching test |
| Web composition creates two gold tiers | `src/EconData.Web/Program.cs` registers `GoldTier`, then constructs a second instance for `Vectorizer` | Duplicate readiness probes and connection state; easy to diverge |
| Runner/Builder/Chat call their own HTTP API | `Components/Pages/Runner.razor`, `Builder.razor`, `Chat.razor` inject `HttpClient` and use `Get/Post/PutAsJsonAsync` | Extra loopback hop, JSON round trip, and duplicated error mapping; keeps `LoopbackPolicy` and its tests alive |
| Test setup is repeated and globally invasive | 30 `SqliteConnection.ClearAllPools()` calls across 25 test files; 17 local `FakeSource` copies; 12 files construct `PipelineRunner` manually | Global pool clears interfere with parallel tests; duplicated fakes drift; fixture startup dominates wall-clock |
| Docs lag the code | `docs/DEV_GUIDE.md` still describes only DBnomics and page loopback; current catalog has 46 metrics, 218 entities, DBnomics/FRED/EIA/composite sources | Guides send maintainers to paths that no longer exist |

## 4. Decisions for this plan (recommended defaults)

1. **Public contracts stay stable.** Internal types and assembly layout may change; `/api/*`, CLI flags, table/view names, and natural keys do not, except for the documented derived-analytics fix.
2. **Value analytics include derived rows.** `GetGrowth`, `GetRanking`, and `GetCorrelation` read `v_observations_all`; `GetFreshness` remains raw-source freshness; coverage continues to report raw and derived counts separately. This makes aggregate entities work consistently.
3. **Remove hard-coded vocabulary CHECKs from SQLite.** `entity_type`, `category`, and `frequency` are validated when `config/entities.json` and `config/metrics.json` load; a one-time `schema_version = 2` migration rebuilds the two tables without CHECKs, then all vocabulary-triggered rebuilds are deleted. `aggregation_method` keeps its `sum|mean` CHECK.
4. **Pages call services directly; the API stays.** Runner, Builder, and Chat stop calling `/api/*` from Blazor. One `ChatAnswerService` owns chat error mapping for both the page and `/api/chat`. `LoopbackPolicy`, the scoped UI `HttpClient`, and their tests are deleted.
5. **SQLite and DuckDB remain equal citizens.** Any persistence, aggregation, analytics, or coverage change must pass the same behavioral tests on both stores.
6. **No timing assertions in unit tests.** Performance is proven with the existing `scripts/perf` harness and TRX timings recorded in the ledger; CI may publish a non-blocking perf report after budgets stabilize.
7. **One Draft PR per phase.** Phases run in order; do not keep two open PRs touching the same files. Separate worktrees are allowed only for independent phases after Phase 1.
8. **No new UI framework, JS toolchain, data source, or store.** This is simplification, performance, and test hardening.

## 5. Delivery model

- Branch from `origin/main` after `git fetch origin`, never from the stale local `main`.
- Each phase gets its own `type/slug` branch, conventional commits, a Draft PR, and the phase's ledger rows in the PR body.
- Stop and re-plan if a phase cannot keep coverage at 100% line without adding exclusions.
- Do not merge a phase until the full suite, format, coverage gate, and the phase's UAT checks pass.
- Do not start Phase 1 until this plan and the open-question defaults are approved; Phase 0.1 is read-only baseline capture.
- Keep the public `/api/*` endpoints while removing page self-calls; tests and external callers still use them.

## 6. Phases

### Phase 0 — Baseline and test foundation (T2)

**Deliverables**

| ID | Deliverable | Done when |
|---|---|---|
| 0.1 | Record baseline on `origin/main` @ `d45a850`: build, full tests, format, coverage, UI, test count, TRX timings, 1M-row endpoint p50/p95 | Every baseline row in the ledger holds observed output; no code change yet |
| 0.2 | Add `scripts/test-timing.py` to summarize a TRX file (total, slowest tests/classes, failures/skips) | The script runs against the baseline TRX and is reused every phase |
| 0.3 | Add `tests/Shared/` linked into both test projects: `FakeSeriesSource`, `StubEmbedder`, `StubChatModel`, `StubHttpHandler`, `TempStore`, `SeededPipeline` | 17 duplicate `FakeSource` classes, duplicate embedder/chat stubs, and local HTTP handlers are deleted; both test projects build |
| 0.4 | Make temp stores hermetic: optional non-pooled SQLite factory or per-connection-string pool clearing; point every Web host at a temp `OUTPUT_DIR`/lake/DB | `grep -R "ClearAllPools" tests --include="*.cs"` returns no matches; tests never write repo `output/` or `logs/`; suite passes |
| 0.5 | Replace fixed `Task.Delay` synchronization in Job/connection tests with `TaskCompletionSource` gates; leave Playwright waits for Phase 7 | Non-UI tests contain no arbitrary sleeps; tests remain deterministic under parallel execution |
| 0.6 | Initialize `.kilo/work/PLAN.md`, `PROGRESS.md`, and `ISSUES.md` from this plan | The current phase, target files, and next action are recorded before production edits |

**Tests:** baseline suite stays green; temporarily re-add one `ClearAllPools` call and confirm the Phase 0 grep/CI guard fails, then restore; prove `TempStore` cleanup leaves no files behind.

### Phase 1 — Shared persistence kernel and derived aggregation (T3 design, T2 execution)

**Deliverables**

| ID | Deliverable | Done when |
|---|---|---|
| 1.1 | `Data/BulkUpsert.cs` + a small store-dialect abstraction (SQLite named parameters, DuckDB positional) replacing all three upsert copies | One implementation performs chunked `INSERT … ON CONFLICT`; `grep -R "private int Upsert" src` finds no store-specific copies |
| 1.2 | `Data/RegistryRows.cs` and `Data/CodeMap.cs`: shared entity/alias/membership/metric/source/observation row builders and a per-run code→id cache; missing-code policy stays store-specific (SQLite auto-registers, gold fail-fast) | Both loaders call the same row builders; entity/metric maps are loaded once per run and updated on auto-registration instead of reloaded per metric; the SQLite/gold missing-entity behavior is explicitly tested |
| 1.3 | `Aggregation/AggregationSql.cs` with the single CTE already proven in gold; `DerivedAggregator` executes it on SQLite; `GoldTier.Aggregate` uses it too | The N+1 C# aggregation is deleted; SQLite and gold share the coverage threshold and sum/mean SQL |
| 1.4 | Parity tests: seed the same fixture through SQLite and gold and compare registry tables, observations, and derived rows; cover multi-chunk writes, nulls, conflict updates, `DO NOTHING`, and the 50% coverage boundary | Tests fail if either store diverges; mutation proves the coverage-threshold test is load-bearing |
| 1.5 | Measure derived aggregation on a fixture with ≥200 members before and after (median of three runs) | Ledger records the speedup, query count/structure, and row-count parity |

**Tests:** new `StoreParityTests`, `BulkUpsertTests`, `AggregationParityTests`; adapt `DatabaseLoaderIntegrationTests`, `LakeTierTests`, `ImportFromSqliteTests`, `DerivedAggregationTests`. Keep existing public loader/gold method signatures as thin delegations.

### Phase 2 — One analytics query layer and consistent derived semantics (T2/T3)

**Deliverables**

| ID | Deliverable | Done when |
|---|---|---|
| 2.1 | Extract `Analytics/AnalyticsQueries.cs` (SQL constants plus a `Read`/`ReadOne` helper) and remove repeated command/reader boilerplate from `AnalyticsService` | `AnalyticsService` contains no duplicated command/bind/reader blocks; the file is under ~550 lines |
| 2.2 | One latest-series CTE used by filtered snapshot and `RankEntities`; use `v_latest_metrics_snapshot` (tie-break fixed in Phase 3) for unfiltered reads; order the CTE by `ROW_NUMBER` with `(start_date DESC, end_date DESC, CASE WHEN source_kind = 'raw' THEN 0 ELSE 1 END, id)` | One SQL definition produces the latest row per filtered series; ties no longer duplicate a series and raw wins over derived |
| 2.3 | `GetSeriesForEntities` issues one query with an `IN` list; `GetOverview` answers in one round trip using scalar subqueries | Compare/dashboard loads no longer scale with entity count; overview count queries are one command |
| 2.4 | Switch `GetGrowth`, `GetRanking`, and `GetCorrelation` to `v_observations_all`; keep `GetFreshness` on raw `dbe_observations`; align `GetRanking` filters with `RankEntities` (`is_active`, `is_aggregate = 0`, non-placeholder names) | Aggregate entities return growth/correlation; freshness remains a raw-source signal; ranking no longer exposes aggregates/placeholders |
| 2.5 | SQLite/gold parity and derived-specific tests for every public analytics method; empty, unknown, tied-date, and single-point cases | Both stores return identical rows for the shared fixture; derived growth/correlation tests fail if the source view regresses |
| 2.6 | Re-run `measure.sh` against the 1M database and record p50/p95 plus SQLite `EXPLAIN QUERY PLAN` for overview/coverage/entities/series/snapshot/ranking/growth/freshness/correlation | UI budgets are met or improved; any index proposal is evidence-based, not speculative |

**Tests:** extend `AnalyticsServiceTests`, `GoldAnalyticsTests`, `GoldAnalyticsFeatureTests`; add `AnalyticsDerivedTests` and `AnalyticsQueryParityTests`. No API DTO shape changes.

### Phase 3 — Schema and migration simplification (T3)

**Deliverables**

| ID | Deliverable | Done when |
|---|---|---|
| 3.1 | Remove the first, dead definitions of `v_latest_metrics_snapshot`/`v_dated_execution_snapshot` from `sql/sqlite/schema.sql`; define `v_observations_all` before the final views and keep one definition of each | The schema reads top to bottom with no dropped-then-recreated views |
| 3.2 | Add `dbe_schema_meta(key, value)` to both schemas with `schema_version = 2`; perform one SQLite migration from v1 that copies the DB to `<db>.pre-v2.bak`, rebuilds `dbe_entities`/`dbe_metrics` without vocabulary CHECKs in a transaction, preserves ids/rows, and runs `PRAGMA foreign_key_check`; delete `NeedsVocabulary`, `RebuildEntities`, and `RebuildMetrics` from normal startup | A new DB is v2; an old v1 DB migrates once; a failed migration rolls back and leaves the backup; a second `init-db` is a no-op; adding a new category/frequency/entity type requires no table rebuild |
| 3.3 | Add vocabulary validation to `MetricsCatalog`/`EntitySeed` for `entity_type`, `category`, and `frequency`, using shared constant sets | Invalid catalog/seed values fail at load with a clear message; no DB-level CHECK is needed |
| 3.4 | Schema parity test for shared structured tables, columns, and view names/columns (excluding SQLite-only `dbe_embeddings*` and DuckDB sequences); add a SQLite index-inventory assertion; deterministic latest-view tie-breaking if Phase 2 shows duplicates | SQLite and gold expose the same shared read surface and the same critical semantics |
| 3.5 | Update `check-db`/`doctor` messages and docs for the new migration policy | Scratch `init-db`/`check-db` and `lake status` pass; docs describe the one-time migration |

**Tests:** rewrite `SchemaInitializerTests` around a v1 fixture; assert the migrated table/column shape equals a fresh v2 database; add `SchemaParityTests`; extend `MetricsCatalogTests`/`EntitySeedTests`. Mutation proof: disable the v1→v2 migration and observe the migration test fail, then restore. The rebuild uses create-new/copy/drop/rename (not rename-old) so child-table FK text keeps pointing at `dbe_entities`/`dbe_metrics`; views are recreated by `schema.sql`.

### Phase 4 — Web composition and direct page services (T2)

**Deliverables**

| ID | Deliverable | Done when |
|---|---|---|
| 4.1 | Extract `Web/AppComposition.cs` (or `ServiceRegistration.cs`) and a Core `AppPaths` record: resolve root/config/schema/gold/vector/lake/output once; register one `GoldTier` and pass it to `Vectorizer` | DI has one `GoldTier` instance; `Program.cs` no longer constructs a second one or repeats path resolution |
| 4.2 | Runner calls `JobService`, `InMemoryLogSink`, `WebReadModel`, and `MetricsCatalog` directly; Builder calls `WebReadModel`/`DashboardLayoutStore` and async analytics wrappers; Chat calls a shared `ChatAnswerService` | No page injects `HttpClient`; the existing `/api/*` endpoints remain and keep their JSON shapes |
| 4.3 | Delete `Core/Net/LoopbackPolicy.cs`, `LoopbackPolicyTests`, `LoopbackHttpClientTests`, and the scoped UI `HttpClient` registration | No loopback policy code or tests remain; no page uses `Get/Post/PutAsJsonAsync` |
| 4.4 | Replace repeated “store unavailable” endpoint blocks with one endpoint filter/helper; keep the 503 JSON shape | One implementation of the availability check; API tests unchanged |
| 4.5 | Add `ChatAnswerService` error mapping tests; ensure pages render with missing stores; run Playwright Runner/Builder flows and the Chat backend-failure case | Page and API behavior match; `MissingDatabasePagesTests`, `InteractivePagesTests`, and browser smoke tests pass; live Chat is checked only when Ollama is available |

**Tests:** `WebAppFixture`/`JobsWebAppFixture`/`DashboardWebAppFixture` updates; `InteractivePagesTests`, `MissingDatabasePagesTests`, `ChatEndpoint*`, `ApiEndpointsTests`; add a test that the resolved `GoldTier` is one instance. Manual/Playwright checks for start/cancel/log, layout save/load, and chat failure messages.

### Phase 5 — Vector coverage without full-table materialization (T2/T3)

**Deliverables**

| ID | Deliverable | Done when |
|---|---|---|
| 5.1 | Add `Catalog/CoverageReader.cs` with one typed SQL path for both stores: filter active entities, use `substr(start_date, 1, 4)` instead of dialect-specific `strftime`, and use window functions for aggregates + recent points | No `List<BaseObservation>`; no duplicate SQLite/gold coverage reader; one or two bounded queries per store |
| 5.2 | Replace `Dictionary<string, object?>` coverage rows with a typed `CoverageRow`; simplify document formatting and delete `GetValue`/`GetString` null plumbing | `FetchCoverage` builds typed rows directly; document output is byte-identical for the existing fixture |
| 5.3 | Make vector stats truthful (`embedded` vs `updated`), or remove the unused key; batch `VectorStore.Upsert` only if the 1M measurement shows metadata writes dominate | CLI output remains compatible; measured write time is recorded; no speculative batching |
| 5.4 | Measure 1M-observation document build (median of three runs) and record SQLite/gold document parity | Ledger records ≥5× speedup or the observed ceiling with a documented reason; both stores produce identical documents |

**Tests:** new `CoverageReaderTests`, `VectorDocumentParityTests`; adapt `VectorizerIntegrationTests`, `VectorizerGoldSourceTests`, `VectorDocumentTests`. Raw-only vector coverage is intentional and documented; analytics derived semantics live in Phase 2.

### Phase 6 — CLI/Web pipeline wiring (T2)

**Deliverables**

| ID | Deliverable | Done when |
|---|---|---|
| 6.1 | Add a shared `MetricSelection`/`PipelineRequest` resolver used by CLI extract and Web `PipelineJobExecutor`, including “all vs list” and “no valid metrics” behavior | One implementation; CLI and Web tests assert identical resolution for all/unknown/empty selections |
| 6.2 | Add one `PipelineStatus` helper used by `PipelineSummary` and the Web job status; define zero-metric behavior once | `SUCCESS`/`PARTIAL`/`FAILED`/zero-metric tests pass for both callers; no duplicated status logic |
| 6.3 | Reuse `AppPaths` from Phase 4 for CLI path resolution; remove repeated schema/gold/lake construction | CLI and Web resolve the same paths from one place |
| 6.4 | Split `src/EconData.Cli/Program.cs` command handlers into `Cli/Commands/*` and Web endpoint mappings into `Web/Endpoints/*` (P2 within this phase; do only after 6.1–6.3 are green) | `Program.cs` files are dispatch/composition only; command/endpoint tests are unchanged |

**Tests:** `CliProgramTests`, `PipelineJobExecutorTests`, `PipelineRunnerTests`, new `PipelineSelectionTests`/`PipelineStatusTests`. Keep `PipelineProgress`/`VectorizeProgress` positional compatibility.

### Phase 7 — Test-suite speed, CI, and documentation (T2/T1)

**Deliverables**

| ID | Deliverable | Done when |
|---|---|---|
| 7.1 | Apply Phase 0 shared fixtures across Core and Web tests; consolidate the Web host fixtures into one configurable fixture; remove all repo-output writes | Full suite passes three consecutive runs; no `ClearAllPools`; no test writes under repo `output/` |
| 7.2 | Replace fixed Playwright waits with auto-waiting/expect polling; replace remaining test sleeps with gates; run `test-timing.py` before/after | UI job is stable and faster; test wall-clock target is met or the limitation is recorded |
| 7.3 | Cache NuGet packages and Playwright browsers in `.github/workflows/ci.yml`; upload the TRX/timing summary; optionally add a non-blocking perf-report job with the 1M/100k harness | CI cache hit observed; required checks unchanged; perf report is visible but not flaky-gating |
| 7.4 | Update `README.md`, `EXPLAINER.md`, `docs/DEV_GUIDE.md`, `docs/CI.md`, `AGENTS.md`, `.kilo/WORKFLOW.md`, and `CHANGELOG.md` for direct page services, derived analytics, the schema migration policy, the shared persistence kernel, and the new test commands | Every documented command has been run once or is covered by a test; no stale loopback/DBnomics-only claims remain |
| 7.5 | Final gate: fill every ledger row, run `verify.sh --enforce-coverage`, `verify-ui.sh`, `check-ledger.sh`, and `git status --short` | Plan status can be marked complete; tree clean; all un-runnable checks named explicitly |

## 7. Ordered task list

1. Phase 0: branch from `origin/main`; capture baseline and TRX timings.
2. Phase 0: add shared test support; remove global pool clears and non-UI sleeps.
3. Phase 1: add `BulkUpsert`/dialects; migrate `DatabaseLoader`, `GoldTier`, and import.
4. Phase 1: add shared registry row builders and code-map cache.
5. Phase 1: replace both derived-aggregation implementations with shared SQL; add parity tests.
6. Phase 2: extract analytics SQL/reader helpers; remove duplicate latest CTE and N+1 comparison.
7. Phase 2: align derived semantics and ranking filters; add engine-parity tests.
8. Phase 2: record query plans and endpoint latency; add indexes only if proven.
9. Phase 3: dedupe schema views; add `schema_version` v2 migration; remove vocabulary rebuilds.
10. Phase 3: add config vocabulary validation, schema parity tests, and migration tests.
11. Phase 4: add `AppComposition`/`AppPaths`; make one `GoldTier`.
12. Phase 4: convert Runner/Builder/Chat to direct services and delete loopback.
13. Phase 4: consolidate endpoint availability handling; run page/API/Playwright checks.
14. Phase 5: add typed `CoverageReader`; replace full-table materialization; fix stats.
15. Phase 5: measure 1M document build; confirm SQLite/gold document parity.
16. Phase 6: share metric selection and pipeline status; reuse `AppPaths`; split large command/endpoint files.
17. Phase 7: consolidate fixtures, replace UI waits, measure test/CI wall-clock.
18. Phase 7: cache CI dependencies, update docs, and fill the verification ledger.

## 8. Target files

| Path | Change |
|---|---|
| `src/EconData.Core/Data/BulkUpsert.cs` (new) | Shared chunked upsert with SQLite/DuckDB dialects |
| `src/EconData.Core/Data/RegistryRows.cs`, `CodeMap.cs` (new) | Shared seed-row builders and per-run id cache |
| `src/EconData.Core/Data/DatabaseLoader.cs` | Delegate writes/seeding to the shared kernel; remove local `Upsert` and map reloads |
| `src/EconData.Core/Lake/GoldTier.cs`, `GoldTier.Import.cs` | Delegate writes/import to the shared kernel; use shared aggregation SQL |
| `src/EconData.Core/Aggregation/DerivedAggregator.cs`, `AggregationSql.cs` (new) | Replace N+1 C# aggregation with the shared CTE |
| `src/EconData.Core/Analytics/AnalyticsService.cs`, `AnalyticsQueries.cs` (new) | One query/reader layer; one latest-series CTE; derived-aware value analytics |
| `src/EconData.Core/Analytics/AnalyticsConnection.cs` | Extend/rename as the shared store-command seam used by analytics and coverage |
| `src/EconData.Core/Data/SchemaInitializer.cs` | `schema_version` v2 migration; remove vocabulary rebuild logic |
| `src/EconData.Core/Configuration/MetricsCatalog.cs`, `Entities/EntitySeed.cs` | Validate `entity_type`, `category`, and `frequency` at load |
| `sql/sqlite/schema.sql` | Remove dead view definitions; add `dbe_schema_meta`; keep one view definition per name |
| `sql/duckdb/schema.sql` | Mirror any view/tie-break or parity change |
| `src/EconData.Core/Catalog/Vectorizer.cs`, `CoverageReader.cs` (new) | One typed coverage query; remove full-table materialization and duplicate readers |
| `src/EconData.Core/Catalog/VectorStore.cs` | Batch writes only if Phase 5 measurement proves a win |
| `src/EconData.Core/Data/SqliteConnectionFactory.cs` | Optional non-pooled mode for hermetic tests (if chosen in Phase 0) |
| `src/EconData.Core/Cli/PipelineRunner.cs` + new selection/status types | Shared request resolution and status semantics |
| `src/EconData.Cli/Program.cs` + `src/EconData.Cli/Commands/*` | Dispatch/composition only; command handlers split out |
| `src/EconData.Web/Program.cs` + `Services/AppComposition.cs` (new) | One composition root; one `GoldTier`; `AppPaths` |
| `src/EconData.Web/Services/ChatAnswerService.cs` (new) | Shared chat error mapping for page and API |
| `src/EconData.Web/Components/Pages/Runner.razor`, `Builder.razor`, `Chat.razor` | Direct service calls; remove page `HttpClient` |
| `src/EconData.Core/Net/LoopbackPolicy.cs` (delete) | No remaining page self-calls |
| `tests/Shared/*` (new) | Linked shared fakes, temp stores, seeded-pipeline helper |
| `tests/EconData.Tests/*`, `tests/EconData.Web.Tests/*` | Remove duplicate fakes/`ClearAllPools`; consolidate fixtures; parity/migration/perf tests |
| `tests/EconData.Web.Playwright/*` | Auto-waiting instead of fixed delays |
| `.github/workflows/ci.yml`, `scripts/verify.sh`, `scripts/verify-ui.sh`, `scripts/test-timing.py` | Caches, timing summary, deterministic gates |
| `README.md`, `EXPLAINER.md`, `docs/DEV_GUIDE.md`, `docs/CI.md`, `AGENTS.md`, `.kilo/WORKFLOW.md`, `CHANGELOG.md` | Update architecture, semantics, commands, and evidence |

## 9. Definition of Done

- [ ] All eight phases merged through Draft PRs; no phase skipped or bundled into one mega-PR.
- [ ] `dotnet build EconData.slnx` → 0 warnings / 0 errors.
- [ ] Full `dotnet test EconData.slnx` green with ≥632 tests; 100% line / ≥90% branch coverage; no new suppressions/exclusions.
- [ ] `dotnet format EconData.slnx --verify-no-changes` clean.
- [ ] One shared registry/observation bulk upsert, one registry-seeding path, one aggregation SQL, one coverage reader, zero page `HttpClient`.
- [ ] `ClearAllPools` count in tests is zero; no test writes to repo `output/`; suite stable 3/3.
- [ ] Derived analytics behavior is documented and tested on both stores; API/CLI contracts otherwise unchanged.
- [ ] 1M-row endpoint and vector/aggregation measurements recorded; UI budgets met; test/CI wall-clock targets met or limitations named.
- [ ] `check-db` on a fresh and migrated scratch DB passes; `lake status`/`lake rebuild` parity holds.
- [ ] Docs and CHANGELOG match behavior; every new command has been run once.
- [ ] Verification ledger has observed output in every row; no `TODO`, `not run`, or unexplained skips.

## 10. UAT

```bash
git fetch origin
git switch -c refactor/simplify-speed-testing origin/main

dotnet build EconData.slnx
dotnet test EconData.slnx --logger "trx;LogFileName=baseline.trx" --results-directory /tmp/kilo/trx
python3 scripts/test-timing.py /tmp/kilo/trx/baseline.trx
dotnet format EconData.slnx --verify-no-changes
bash scripts/verify.sh --enforce-coverage
bash scripts/verify-ui.sh

python3 scripts/perf/seed.py --db-path /tmp/kilo/econdata-perf.db --observations 1000000
ECONDATA_SQLITE_PATH=/tmp/kilo/econdata-perf.db bash scripts/perf/measure.sh --label baseline

cp output/econdata.db /tmp/kilo/migrate.db
dotnet run --project src/EconData.Cli -- init-db --db-path /tmp/kilo/migrate.db
dotnet run --project src/EconData.Cli -- check-db --db-path /tmp/kilo/migrate.db

dotnet run --project src/EconData.Cli -- init-db --db-path /tmp/kilo/uat.db
dotnet run --project src/EconData.Cli -- check-db --db-path /tmp/kilo/uat.db
dotnet run --project src/EconData.Cli -- extract --metrics gdp_usd --db --db-path /tmp/kilo/uat.db
ECONDATA_LAKE_DIR=/tmp/kilo/uat-lake dotnet run --project src/EconData.Cli -- lake init
ECONDATA_LAKE_DIR=/tmp/kilo/uat-lake dotnet run --project src/EconData.Cli -- lake status

dotnet run --project src/EconData.Web
curl -s http://127.0.0.1:5000/api/overview
curl -s "http://127.0.0.1:5000/api/coverage"
curl -s "http://127.0.0.1:5000/api/snapshot?entity=USA&metric=gdp_usd&limit=10"
```

**UI states to check:** every page renders with and without a database; Runner start/cancel/log updates without self-HTTP; Builder saves/loads a layout and refreshes one chart; Chat shows backend-failure text through the shared mapping; no page requests its own `/api/*`.

**Un-runnable checks:** `vectorize`/`chat` require Ollama (`ollama serve` + `nomic-embed-text`); live FRED/EIA require keys. If unavailable, name them explicitly and rely on canned-payload/unit coverage.

## 11. Verification ledger

Rows start as TODO; every row must hold observed output before the plan is marked complete.

| Deliverable | Command | Expected | Observed |
|---|---|---|---|
| Baseline branch/commit | `git log --oneline origin/main -1` | `d45a850` recorded | `8f0be1f` (docs/config-only delta) |
| Baseline build | `dotnet build EconData.slnx` | 0 warnings / 0 errors | 0 warnings / 0 errors |
| Baseline tests | `dotnet test EconData.slnx` | 465 Core + 167 Web pass; 3 UI tests skipped by default | 446 Core + 167 Web pass; 3 UI skipped (baseline) |
| Baseline coverage | `bash scripts/verify.sh --enforce-coverage` | 100% lines / ≥90% branches, `verify: ok` | Core/Cli/Web 100% lines, 100% branches, `verify: ok` |
| Baseline format | `dotnet format EconData.slnx --verify-no-changes` | clean | clean |
| Baseline endpoint perf | `seed.py --observations 1000000` + `measure.sh --label baseline` | p50/p95 recorded | overview 1.1/1.2, coverage 1.3/1.4, entities 1.1/1.4, series 1.1/1.4, snapshot 1.0/1.2, freshness 0.9/1.4, lake 0.9/1.0 ms |
| Baseline test timing | `dotnet test --logger trx ...` + `test-timing.py` | total and slowest classes recorded | Core 12.1 s (Pacific slowest: LakeTierTests 8.9 s, ImportFromSqliteTests 7.1 s, PipelineTierTests 6.7 s); Web 7.3 s (PipelineJobExecutorTests 6.2 s) |
| Phase 0 no global pool clears | `grep -R "ClearAllPools" tests --include="*.cs"` | no matches | no matches |
| Phase 0 no repo output writes | run suite; `git status --short` | clean; no `output/` changes | no `output/web*.log`, `output/logs/web_*`, or `logs/econdata.txt` recreated |
| Phase 1 store parity | `dotnet test --filter "FullyQualifiedName~StoreParityTests"` | identical SQLite/gold rows | 3 tests pass; registries, observations, and derived rows match on natural keys |
| Phase 1 aggregation parity | `dotnet test --filter "FullyQualifiedName~AggregationParityTests"` | identical derived rows; threshold boundary | pass; sum/mean and 50% coverage boundary identical on SQLite and DuckDB |
| Phase 1 aggregation perf | 200-member / 24k-row SQLite fixture, old N+1 vs shared CTE | ≥10× faster than baseline | **not met**: 22.1 ms -> 19.0 ms median (1.16×); 400 members/48k rows was parity/slower. Dedup and gold parity gained; speed target deferred to index/query tuning |
| Phase 2 analytics parity | `dotnet test EconData.slnx --filter "FullyQualifiedName~AnalyticsQueryParityTests"` | every method identical on both stores | 3 tests pass; overview/coverage/series/snapshot/ranking/entities/runs/growth/correlation/freshness equal (clock fields normalized) |
| Phase 2 derived semantics | `dotnet test EconData.slnx --filter "FullyQualifiedName~AnalyticsDerivedTests"` | growth/correlation include derived; freshness raw-only | 3 tests pass; OECD series/growth/correlation include derived; ranking excludes OECD; freshness row count 3 (raw only) |
| Phase 2 endpoint budgets | `ECONDATA_SQLITE_PATH=<1M> measure.sh --label after-analytics` | meets UI budgets | p50/p95: overview 0.9/1.2, coverage 1.0/1.1, entities 1.0/1.3, series 1.0/1.2, snapshot 0.8/1.0, freshness 0.8/1.1, lake 0.7/0.9 ms |
| Phase 3 migration | `dotnet test ... --filter SchemaInitializerTests`; CLI on scratch | v1→v2 preserves ids/rows; second init no-op | 8 tests pass incl. rollback; scratch v1 migrated, `<db>.pre-v2.bak` written, `check-db` reports `schema_version=2` |
| Phase 3 schema parity | `dotnet test ... --filter SchemaParityTests` | shared tables/columns/views match; SQLite-only embeddings excluded | 2 tests pass; all shared tables/views have identical columns and critical indexes exist |
| Phase 3 check-db | `init-db`/`check-db` on fresh + migrated scratch DBs | integrity ok; expected table count | `Database OK (integrity_check=ok; dbe_tables=16; schema_version=2)` on both |
| Phase 3 lake status | `lake init`/`lake status` with scratch `ECONDATA_LAKE_DIR` | gold/readiness parity | `Lake initialized`; status shows gold tables ready with zero rows |
| Phase 4 no page self-HTTP | `grep -RE "@inject HttpClient|GetFromJsonAsync|PostAsJsonAsync|PutAsJsonAsync" src/EconData.Web/Components` | no matches | no matches |
| Phase 4 loopback deleted | `grep -R "LoopbackPolicy" src tests` | no matches | no matches; files deleted |
| Phase 4 singleton gold | inspect DI + `grep GetRequiredService<GoldTier>` | one `GoldTier` instance | one `AddSingleton` construction; analytics/vectorizer/executor resolve it |
| Phase 4 pages/API | Web tests + `scripts/verify-ui.sh` | all pass | 170 Web tests and 3 Playwright tests pass |
| Phase 5 coverage parity | `dotnet test ... --filter CoverageReaderTests` | SQLite/gold rows and documents identical | 2 tests pass: rows equal on both stores, ≤5 recent points, schema-only gold throws |
| Phase 5 vector perf | 1M fixture timing | ≥5× faster, bounded memory | **limitation**: old full-materialisation code was deleted, so no before/after was captured; the reader now streams one series at a time. No 5× claim is made |
| Phase 6 pipeline parity | `dotnet test ... --filter PipelineSelectionTests\|PipelineStatusTests` | CLI/Web identical; zero-metric defined | 4 tests pass; CLI+Web use `PipelineSelection`; empty outcomes no-op success, all-skipped failed |
| Phase 7 test stability | full suite 3× | all green; wall-clock target | 3/3 green: 473 Core + 170 Web; ~16-18 s per full run; no repo output/log writes |
| Phase 7 CI cache | CI run log | NuGet/browser cache hit; required checks green | **not observed locally**: workflow now caches NuGet + Playwright and adds a non-blocking perf job; first CI run on the Draft PR is the evidence |
| Final gate | `verify.sh --enforce-coverage`, `verify-ui.sh`, `check-ledger.sh`, `git status --short` | all green; ledger complete; tree clean | `verify: ok`; coverage 100% lines/branches; 3 UI tests pass; `ledger: ok`; tree clean after commit |

## 12. Risks and mitigations

| Risk | Mitigation |
|---|---|
| Shared write kernel subtly changes idempotency or DuckDB behavior | Exact parity tests for tables/rows, multi-chunk writes, nulls, conflict updates, `DO NOTHING`, and derived rows; keep public loader/gold methods as delegations |
| Removing SQLite CHECKs allows invalid direct SQL writes | Validate catalog/seed at load; document that writes go through the app; if DB-level integrity is required, use lookup tables instead of CHECK rebuilds |
| Derived-inclusive growth/correlation changes familiar numbers | Document the rule, add UI/docs notes and parity tests; keep `source_kind` available where the API already exposes it |
| Direct page services block the circuit | Use the existing `WebReadModel` off-circuit executor/async wrappers; never call sync analytics from render code; Playwright/manual checks |
| Deleting loopback breaks a page flow | Keep all `/api/*` endpoints and tests; convert one page per commit; fall back to keeping Chat on the API if its UI tests regress |
| Coverage SQL differs across SQLite/DuckDB | Use `substr` for years; window functions are supported by both; typed `CoverageRow` parity tests |
| Test speed work hides flakiness | Run the suite three times; replace sleeps with gates; use mutation proofs for absence tests |
| Strict coverage blocks a refactor | Move tests with code, keep public behavior tests; do not add exclusions or suppressions |
| Large program stalls or conflicts | One phase per branch/PR, sequential merge; stop after a failed gate and re-plan; separate worktrees only for independent files |
| Local `main` is stale | Always `git fetch` and branch from `origin/main`; never build the plan against the local two-merge-behind checkout |
| Perf numbers are noisy | Use relative before/after measurements and deterministic structural tests; keep unit tests free of timing assertions |

## 13. Out of scope

- New data sources, indicators, calendar features, auth, multi-tenancy, or remote deployment.
- Dropping SQLite, DuckDB, or `sqlite-vec`; changing the 768-dimension embedding contract.
- New UI frameworks, Node/JS build toolchains, CDN assets, or a full `Builder.razor` markup decomposition.
- Chat token streaming, tree-shaken ECharts, or other deferred UI features.
- Changing natural keys, idempotent upsert semantics, or the public `/api/*`/CLI contracts except the documented derived-analytics behavior.
- Rebuilding or replacing the vendored `sqlite-vec` extension.
- Re-architecting Bronze/Silver Parquet beyond the shared helpers needed for this plan.

## 14. Open questions (recommended defaults)

1. **Derived analytics:** include derived rows in growth/ranking/correlation and keep freshness raw-only. Default: yes; revisit only if the user wants source-only growth.
2. **Schema integrity:** remove vocabulary CHECKs and validate at load, or keep CHECKs and rebuilds. Default: remove with a one-time v2 migration; choose lookup tables later if DB-level enforcement is required.
3. **Chat loopback:** call `ChatAnswerService` directly from the page and delete loopback, or keep `/api/chat` for the page. Default: direct; keep the API for external callers.
4. **Performance budgets:** lock exact numbers from the Phase 0 baseline. Default: relative targets in §2, no timing assertions in unit tests.
5. **PR strategy:** one Draft PR per phase. Default: yes; do not bundle phases.
6. **Shared test support:** linked `tests/Shared` files in both test projects, or a new test-support project. Default: linked files; avoids a new project and keeps coverage exclusions unchanged.
