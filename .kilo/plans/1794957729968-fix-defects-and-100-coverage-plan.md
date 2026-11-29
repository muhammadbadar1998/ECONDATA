# Fix all reproduced defects and reach 100% line coverage

Status: implementation-ready (planning only; no source changed).
Tier: **T3** for the gold-lifecycle/readiness design and the coverage gate; **T2** for execution; **T1** for docs.
Escalation trigger: second failed verification of the same item, or a coverage gap that cannot be closed without an unjustified exclusion.

## Why this plan

The working docs report 276 passing tests and there is no coverage gate (not re-run in this planning session). Static audit (no `dotnet` on `PATH`; SDK at `~/.dotnet`) found a cluster of P0 data-integrity defects around the gold tier plus a long tail of P1–P3 correctness, UI, job-lifecycle, and documentation defects. The current "gold exists" check is `File.Exists`, so a schema-only gold file silently captures analytics and vectorization.

Baseline coverage is **not measured yet**: it is step 0. Do not claim any coverage number before the first `--coverage` run.

## Acceptance contract (agreed in planning)

- **Coverage**: 100% line coverage of hand-written C# in `EconData.Core`, `EconData.Cli`, and `EconData.Web` (including `Program.cs` and services); branch coverage ≥90% per assembly. Enforced in CI by coverlet + a committed exclusion policy. No Playwright; no bUnit.
- **Excluded from the gate, with a written reason per entry**: generated code (`obj/**`, `*.g.cs`, Razor-generated), `.razor` markup/code-behind, `wwwroot` JS, vendored assets, and auto-property-only DTO records.
- **Environment branches are covered through seams, not exclusions** (OS path selection, runtime version, current directory). If a line is genuinely unexecutable on Linux, use `[ExcludeFromCodeCoverage]` with a comment and list it in the exclusion file.
- **Bugs**: every defect in the ledger below is fixed with a failing-first test. If a candidate cannot be reproduced, its attempted repro is recorded in `.kilo/work/ISSUES.md` and it stays open — it is not silently marked fixed.
- **Delivery**: commit per phase and push to `main`; verify CI after each push. Review the pre-existing uncommitted `.kilo/` changes first and commit them separately (they are not part of this work).

## Defect ledger

Confidence: **A** = confirmed by reading the code path; **B** = code path clear but needs a runtime repro test; **C** = latent/uncertain, test will decide.

| ID | Sev | Defect | Evidence | Conf | Phase |
|---|---|---|---|---|---|
| D01 | P0 | `--db` is mapped to gold, but gold only writes records collected under `plan.Silver`; `extract --db` and `extract --gold` produce zero observations and still exit 0 | `src/EconData.Cli/Program.cs:161`; `src/EconData.Core/Cli/PipelineRunner.cs:217-221,274-283` | A | 1 |
| D02 | P0 | `lake build-gold` calls `EnsureSchema()` before checking for silver; a failed command leaves a schema-only gold file | `src/EconData.Cli/Program.cs:204-211` | A | 1 |
| D03 | P0 | Vectorizer treats a degraded coverage fetch as "documents deleted" and deletes `entity_metric` embeddings and vectors | `src/EconData.Core/Catalog/Vectorizer.cs:184-192,288-296`; `VectorStore.cs:126-154` | A/B | 1 |
| D04 | P0 | Serving readiness is `File.Exists`; schema-only, zero-byte, or corrupt gold is selected by `auto` and accepted by strict `gold` | `src/EconData.Core/Analytics/AnalyticsService.cs:26-34,42-49`; `src/EconData.Web/Program.cs:116` | A | 1 |
| D05 | P1 | `lake build-gold` never prunes raw or derived rows; removed/corrected observations stay served | `GoldTier.cs:226-295,297-311` | A | 1 |
| D06 | P1 | `lake import-from-sqlite` omits aliases, memberships, synonyms, derived rows, `is_active`/`is_latest`/`parent_entity_id`, and pipeline runs; parity checks only entities/metrics/sources | `GoldTier.cs:667-750` | A | 1 |
| D07 | P1 | `import-from-sqlite` does not ensure the gold schema; a fresh run can create a broken/empty gold file before failing | `GoldTier.cs:667-706`; `docs/DEPLOY.md:109-133` | B | 1 |
| D08 | P1 | Growth emits `Infinity`/`NaN` (zero base, sign-changing CAGR); default JSON serialization turns `/api/analytics/growth` into a 500 | `AnalyticsService.cs:397,417-420`; `src/EconData.Web/Program.cs:142` | A/B | 2 |
| D09 | P1 | YoY compares adjacent rows, not same period year-over-year; sub-annual data gets Q4→Q1/Dec→Jan values; `periods` is ignored for YoY; CAGR uses year-string difference | `AnalyticsService.cs:389-409,416` | A | 2 |
| D10 | P1 | Gold stores mean aggregation as `avg`; SQLite requires `mean` (`CHECK` constraint); engine parity broken | `GoldTier.cs:531,588`; `sql/sqlite/schema.sql:212`; `sql/duckdb/schema.sql:126` | A | 2 |
| D11 | P1 | Refused non-entity codes return the code anyway; loader/gold auto-register it as a `country` (e.g. `ANNUAL`) | `EntityResolver.cs:75-82`; `DatabaseLoader.cs:246-274`; `GoldTier.cs:236-261` | A | 2 |
| D12 | P1 | Web jobs report `Succeeded` for failed init, failed rebuild validation, and embedding failures | `PipelineJobExecutor.cs:96-102,165-177,192-226`; `JobService.cs:81-89` | A/B | 2 |
| D13 | P1 | Rebuild ignores its cancellation token; job cancel is unresponsive until rebuild + validation finish | `PipelineJobExecutor.cs:192-226` | A | 2 |
| D14 | P1 | `OpenReadOnly` reuses a `ReadWriteCreate` connection string; hitting `/api/coverage` on a missing DB creates an empty SQLite file | `SqliteConnectionFactory.cs:44-48,69-80`; `Program.cs:137-145` | A | 2 |
| D15 | P1 | Embedding model is not part of `DocHash` or document metadata; changing `OLLAMA_EMBEDDING_MODEL` leaves mixed-model vectors | `Document.cs:27,34`; `Vectorizer.cs:76,103,169-173,227-233` | A | 1 |
| D16 | P1 | Cancel-before-start can leave a job `Running` forever; late progress callbacks mutate terminal state | `JobService.cs:48-76,77,84-109,135-151` | B | 2 |
| D17 | P2 | Builder passes config fields positionally in the wrong order; growth/ranking/correlation are misconfigured; direction is never set; series metric picker was removed | `Builder.razor:616-624` vs `DashboardDtos.cs:5-13`; `Builder.razor:49-109,226,618` | A | 3 |
| D18 | P2 | Builder offers growth/ranking/correlation/freshness but the layout store rejects them; autosave returns 400 | `Builder.razor:43-46`; `DashboardLayoutStore.cs:11-12,115-118` | A | 3 |
| D19 | P2 | Builder can lose a save while `_saving`; `OnLayoutChanged` duplicate keys throw `ArgumentException` (only `JsonException` caught) | `Builder.razor:690-742,313-326` | B | 3 |
| D20 | P2 | Chat posts the current question in history and the orchestrator appends it again | `Chat.razor:97-101`; `ChatOrchestrator.cs:124-135` | A | 3 |
| D21 | P2 | Server emits `"Objective"`, UI compares to `"objective"`; objective answers render with the wrong badge | `Program.cs:204`; `Chat.razor:36` | A | 3 |
| D22 | P2 | Multiple `tool_calls` are echoed to the model but only the first is dispatched; strict providers reject the follow-up | `ChatOrchestrator.cs:173-192` | B | 4 |
| D23 | P2 | Overview/Lake/Entities/Metrics/Runs load data unguarded; `/api/overview` 503 breaks the page on first run; prerender self-calls fail under TestServer | `Overview.razor:101-102`; `Entities.razor:76-79`; `Metrics.razor:66-69`; `Runs.razor:62-65` | A/B | 3 |
| D24 | P2 | Runner clears its own soft error every poll; logs are global and a new job replays previous lines | `Runner.razor:295,365,392`; `Program.cs:173-177`; `InMemoryLogSink.cs:27-38` | A | 3 |
| D25 | P2 | Data page placeholders bind `""`; empty entity/metric queries are enabled | `Data.razor:31,35,157` | B | 3 |
| D26 | P2 | `build-gold` counts skipped partitions as rebuilt and indexes `sourceIds[code]` without a guard | `Program.cs:222-238` | A | 1 |
| D27 | P2 | `lake status` prints silver partitions under the bronze tier | `Program.cs:187-194` | A | 4 |
| D28 | P2 | `LakeStatusService` computes silver row counts twice per status call | `LakeStatusService.cs:42-44`; `SilverTier.cs:166-188` | A | 4 |
| D29 | P2 | `SchemaInitializer.Migrate` (legacy DB additive ALTER) is untested; the "works on an existing DB" invariant is unverified | `SchemaInitializer.cs:53-63` | A | 2 |
| D30 | P2 | `DuckDbSchemaPath` resolves the DuckDB DDL from the parent-of-parent; custom `--schema` paths look in `/duckdb/schema.sql` | `PipelineRunner.cs:72-76` | A | 2 |
| D31 | P2 | Builder markup has an orphaned duplicated block, two Add buttons, and a literal `// close ...` comment | `Builder.razor:60,110-131` | A | 3 |
| D32 | P3 | Runbook uses `import-from-sqlite` without `lake`, claims `lake status` exits 1, and CHANGELOG says build-gold "rebuilds"; doc test only checks `lake <sub>` forms | `docs/DEPLOY.md:109-133`; `CHANGELOG.md:13-15`; `DocCommandTests.cs:24-25` | A | 4 |
| D33 | P3 | Doctor treats any LLM HTTP ≥400 (including 401/404) as pass and reports an empty/schema-only gold as healthy | `DiagnosticsService.cs:108-112,168-205` | B | 4 |
| D34 | P3 | DBnomics paging stops when `num_found` is absent; retry/backoff and multi-page paths are untested | `DBnomicsExtractor.cs:61-79,111-126` | B | 2 |
| D35 | P3 | `--metrics` with no value silently becomes `all` | `Arguments.cs:53-54`; `Program.cs:316` | A | 4 |
| D36 | P3 | `PipelineRunner` with an injected aggregator writes derived rows to SQLite using gold ids; the gold path is inverted | `PipelineRunner.cs:364-371` | C | 2 |
| D37 | P3 | Observation parity is count-only; `MismatchKeys` never contains observations; equal-count divergence reports "ok" | `ImportSummary.cs:19-24`; `GoldTier.cs:736-750` | A | 1 |
| D38 | P3 | `rank_entities` validates direction/limit but not the required metric | `ChatToolValidator.cs:67-76` | B | 4 |
| D39 | P3 | DuckDB positional-parameter rewrite is only exercised indirectly; literal/substring collisions are untested | `AnalyticsConnection.cs:71-94` | C | 2 |
| D40 | P3 | Rebuild swap may leave a stale `.duckdb.wal`; second `build-gold` may hit `computed_at`/`excluded` NULL | `Program.cs:282`; `PipelineJobExecutor.cs:224`; `GoldTier.cs:297-311` | C | 4 |

## Design decisions

1. **One gold readiness predicate.** `GoldTier.IsReady` = file exists AND the gold schema is usable AND `dbe_observations` contains ≥1 row. Cache by `(file length, last write UTC)` so a later build invalidates the check. `AnalyticsService` (`auto` and strict), `Vectorizer`, `LakeStatusService`, doctor, and Web startup all use it. `auto` falls back to SQLite; strict `gold` fails at startup with an actionable message.
2. **`build-gold` reconciles atomically.** Reuse a single `GoldRebuilder` core for `build-gold` and `rebuild`: stage file → seed/upsert all silver partitions → recompute derived rows → validate per-metric counts against silver → atomic swap. On any failure, delete the stage file; the live gold is untouched. Do not call `EnsureSchema` on the live path before validation. `rebuild` stays as the explicit name; both share the implementation.
3. **Flags are truthful.** `--db` = SQLite only. `--gold` writes gold directly from transformed records (no silver dependency). `--silver` writes partitions. Tier combinations are independent and all tested.
4. **Counters are per-store.** Add `SqliteUpserted`/`GoldUpserted` to `PipelineSummary` (additive). `ObservationsUpserted` = distinct observations persisted to at least one structured store (`max`, not sum); `observationsSkipped` never goes negative; unstructured-only runs report skipped as 0 with a tier label.
5. **Vector cleanup requires completeness.** `BuildAllDocuments` returns a result with `Complete`; if coverage reading degraded or gold is unready, `VectorizeAllAsync` skips orphan deletion, reports `CleanupSkipped`, and logs a warning. Healthy runs still delete true orphans. `DocHash` includes the embedding model; `IEmbedder.Model` is added so builders record it.
6. **Import is a complete, staged migration.** Build into a temp gold file, import all tables/columns, validate natural-key parity for every imported table (including observations), then swap. Dry-run reads both sides and writes nothing.
7. **Testability seams instead of mocks; no new packages.** See Phase 0. Razor decision logic moves into plain `.cs` classes; `.razor` markup stays out of the gate.
8. **Coverage gate is a real gate.** `scripts/verify.sh --coverage` runs coverlet and fails on any included file below 100% lines or assembly below 90% branches, printing uncovered `file:line` entries. CI runs it.

## Execution phases

### Phase 0 — Baseline, seams, gate skeleton

| # | Deliverable | Done when |
|---|---|---|
| 0.1 | Capture baseline coverage on the current tree | `dotnet test EconData.slnx --collect:"XPlat Code Coverage"` output parsed; per-assembly line/branch recorded in the ledger |
| 0.2 | `scripts/coverage.py` + `scripts/coverage-exclusions.txt` + `scripts/verify.sh --coverage` | Script fails on a seeded uncovered line, passes on a seeded covered line; exclusion file has a reason per entry |
| 0.3 | CLI seam: extract `CliApp.RunAsync(args, CliContext)` from `Program.Main`; `CliContext` carries root, writers, and factories for `ISeriesSource`/`IEmbedder`/`IChatModel`/`HttpMessageHandler`; add `InternalsVisibleTo("EconData.Tests")` to `EconData.Cli` | Existing CLI behavior unchanged; a test invokes `init-db`/`check-db` hermetically through `CliApp`; `Program.Main` is either exercised by a test or listed as the single justified `[ExcludeFromCodeCoverage]` entry |
| 0.4 | Web config seam: `AppConfig` comes from host `builder.Configuration` (keep `config/appsettings.json` → env → defaults precedence); `WebApplicationFactory` can override with `UseSetting` | A test sets `ECONDATA_SERVING_STORE`/`ECONDATA_SQLITE_PATH` per factory without leaking process env |
| 0.5 | Pure seams: `IChatAnalytics` implemented by `AnalyticsService`; `AnalyticsConnection.ToPositional(sql, names)`; `CliPaths.Root(startDir)`; `AppConfig.ResolveVectorExtensionPath(os)`; `DiagnosticsService` takes `Func<Version>` | Each pure helper has a direct test; no production behavior change |
| 0.6 | Extract Razor logic into `.cs`: widget factory/queries, autosave state machine, page load result, runner poll-once, intent badge | Components delegate; new classes are covered by normal tests |
| 0.7 | Fake harness: fake `ISeriesSource` (multi-page/retry), fake `IEmbedder` (deterministic vectors + failure), fake `IChatModel` (tool calls), temp lake fixture | New fakes live in `tests/` and use no network/Ollama |

### Phase 1 — P0/P1 data integrity (gold + vector + import)

| # | Deliverable | Done when | Fixes |
|---|---|---|---|
| 1.1 | `GoldTier.IsReady` and all call sites | Tests: populated gold ready; schema-only/zero-row/zero-byte/corrupt gold not ready; `auto` serves SQLite; strict `gold` startup fails with a clear message; readiness invalidates after a rebuild | D04 |
| 1.2 | Correct tier flags and gold-only loading | Tests: `--db` → SQLite rows, no gold; `--gold` → gold rows without silver; `--silver` alone; all tiers; idempotent rerun; counters sane | D01, D26 |
| 1.3 | `GoldRebuilder` for `build-gold`/`rebuild` | Tests: removed silver row disappears; removed metric disappears; derived stale rows disappear; empty silver fails and leaves the previous gold untouched; no new gold file on a failed fresh build; unknown partition fails with a report; validation failure preserves live gold | D02, D05, D26, D40 |
| 1.4 | Complete staged `import-from-sqlite` | Tests: aliases/memberships/synonyms/derived/runs/active flags/parent ids imported; dry-run writes nothing (mutation-proven); observation natural-key divergence fails parity; missing schema works on a fresh lake; failure leaves prior gold intact | D06, D07, D37 |
| 1.5 | Vectorizer safety + model identity | Tests: corrupt/unready gold with pre-seeded `entity_metric` embeddings → rows survive and `CleanupSkipped` is reported; healthy run deletes true orphans; model change re-embeds and records the new model; `VectorStore.DeleteOrphans` direct test | D03, D15 |

### Phase 2 — P1/P2 correctness

| # | Deliverable | Done when | Fixes |
|---|---|---|---|
| 2.1 | Growth math: same-period YoY, exact-year CAGR, `periods`, finite output | SQLite + DuckDB tests for annual and synthetic quarterly data; zero base and sign change return 200 with undefined points omitted; endpoint JSON test | D08, D09 |
| 2.2 | Correlation + parity: multi-point formula, zero denominator, category filter, limits, `GetSeriesForEntities` on gold | Both engines assert the same values/shape; empty-result tests | D08, D09 |
| 2.3 | Entity refusal propagates | `ANNUAL` produces no entity/observation in SQLite or gold; a genuinely unknown valid provider code still registers deterministically | D11 |
| 2.4 | Gold mean metadata parity | Gold writes `mean`; both engines assert `aggregation_method`; unknown metric behavior defined and tested | D10 |
| 2.5 | Job lifecycle | Cancel-before-start reaches `Cancelled`; late progress cannot mutate terminal state; failed init/rebuild/vectorize → `Failed`; cancel interrupts rebuild; per-job logs do not bleed; restart after terminal state works | D12, D13, D16 |
| 2.6 | SQLite read-only safety | `OpenReadOnly` uses `Mode=ReadOnly`; a missing DB is not created; analytics endpoints return clean 503/empty responses; `/api/coverage` no longer mutates the filesystem | D14 |
| 2.7 | Schema migration + transformer + extraction | Legacy DB without `tiers_written` migrates; year bounds and unit normalization asserted end to end; multi-page/retry/malformed DBnomics pages; missing `num_found` advances by page length | D29, D34 |
| 2.8 | Schema path resolution | `DuckDbSchemaPath` works for repo, custom `--schema`, and missing sibling; `LakePaths.Sanitize` traversal tests | D30 |
| 2.9 | Aggregator inversion + parameter rewrite | Injected aggregator on the gold path writes gold only; `ToPositional` handles substring names and literal collisions | D36, D39 |

### Phase 3 — P2 Web/UI and job UX

| # | Deliverable | Done when | Fixes |
|---|---|---|---|
| 3.1 | Widget factory + query builder + validation | Matrix test for all 8 widget types; growth sends `kind`/`periods`, ranking sends `period`/`direction`, correlation sends metric A/B; new types save and reload; MaxWidgets enforced server-side | D17, D18 |
| 3.2 | Builder markup and autosave | Orphan block removed; one Add button; metric/entity pickers restored; save retries/coalesces; duplicate layout keys handled; interop failure surfaces an error | D17, D19, D31 |
| 3.3 | Page loaders | Overview/Lake/Data/Entities/Metrics/Runs use a loader result `(data, error)`; 503 renders an empty state; no unhandled exception under WAF; prerender self-calls moved or guarded | D23, D25 |
| 3.4 | Runner + chat UX | Poll loop preserves soft errors; cancel/start branches; chat history excludes the current question; intent badge is case-insensitive; non-JSON error bodies handled | D20, D21, D24 |
| 3.5 | Endpoint coverage | Unknown job kind 400; cancel 404; `since` semantics; layout PUT cancellation; clamps; production exception/HSTS path; 404 re-execute; static asset smoke | D23 |

### Phase 4 — P3 documentation, diagnostics, cleanup

| # | Deliverable | Done when | Fixes |
|---|---|---|---|
| 4.1 | Docs match behavior | README quick start (`--db` = SQLite); DEPLOY runbook uses `lake import-from-sqlite`, correct order, no false exit-code claim; CHANGELOG says reconcile; ISSUES rows closed/resolved | D32 |
| 4.2 | Doc guard covers top-level commands and flags | `DocCommandTests` fails on a bogus top-level command/flag in shipped docs | D32 |
| 4.3 | Doctor truthfulness | 401/404 LLM probe fails; unready gold warns; config-load blocker; vector extension missing; empty/schema-only gold not "healthy" | D33 |
| 4.4 | `lake status` tiers | Bronze prints bronze metrics, silver prints partitions; silver counts computed once | D27, D28 |
| 4.5 | CLI argument validation | `--metrics` without a value is a usage error; unknown flags reported; help text matches | D35 |
| 4.6 | Chat tool validation | `rank_entities` requires a metric; multiple tool calls are either all dispatched or only the executed one is echoed | D22, D38 |
| 4.7 | Runtime checks from D40 | Double `build-gold` does not violate `NOT NULL`; stale WAL is removed/handled on swap; tests capture both | D40 |

### Phase 5 — Coverage close-out (100%)

Fill the gap backlog below; do not lower thresholds. Start with the highest-risk untested code.

| # | Deliverable | Done when |
|---|---|---|
| 5.1 | Chat/RAG path | `ChatOrchestrator` intent parse/fallback, tool loop cap, validation/dispatch, argument coercion, formatting, tail; `RagAnswerer` message building; `ChatCommand.PreflightAsync`; `ChatRepl` I/O branches |
| 5.2 | Catalog/vector path | `VectorStore` ensure-table/upsert mismatch/search guards; `DocumentFormatting` parse/number branches; `Vectorizer` connectivity, empty docs, embedding failure, coverage skip, lookup fallbacks |
| 5.3 | Lake path | `BronzeTier` unknown metric/empty series/malformed JSON; `SilverTier` zero rows/missing partition/stale sidecar; `GoldTier` auto-register, seed skips, dry-run absent, rebuild skips, `Aggregate` unknown/mean; `LakePaths` sanitize/relative/unique run id |
| 5.4 | Analytics/diagnostics | CAGR, multi-point correlation, category filter, lag-null, clamps; doctor config/runtime/view/aggregates/vector/embedder branches; `AnalyticsConnection` rewrite |
| 5.5 | Data/transform/config | Loader auto-register/log-failure/empty derived; initializer guards/migrate/catch; factory in-memory; transformer normalization/year bounds; unit normalizer unary/division/parens/format errors; period parser slash/quarter/invalid; catalog/entity seed invalid JSON; `AppConfig` OS path via seam; `LoggingSetup` sink branches |
| 5.6 | CLI/pipeline | `Arguments` edge cases; `CliPaths` walk/fallback; `PipelineRunner` guards/missing ids; `PipelineTiers`; `ImportSummary`; `LakeImportCommand` write-silver guard; all CLI commands through `CliApp` |
| 5.7 | Web services/endpoints | `PipelineJobExecutor` every job kind; `InMemoryLogSink` trim/since/concurrency; `DashboardLayoutStore` save failures/concurrency/validation; all endpoints' 400/404/limit branches; page loaders |
| 5.8 | Gate is green | `bash scripts/verify.sh --coverage` reports 100% included-line and ≥90% branch, with no excluded line lacking a reason |

**Mutation checks (Tier 1) required** for absence/no-op claims: readiness (`IsReady` forced true), dry-run import, cancel guard, orphan-cleanup skip, growth finite guard, doc command guard.

### Phase 6 — Verify and ship

1. Run the full gate and UAT below.
2. Re-read the whole diff; delete dead code and speculative options (Phase 3 of the workflow).
3. Update `.kilo/work/PLAN.md` (archive the old plan), `PROGRESS.md`, `ISSUES.md`; close or re-scope every ledger row.
4. Commit per phase with `type(scope): summary`; update `CHANGELOG.md` for user-facing changes; push to `main`.
5. Confirm CI green on the pushed SHA; record the run URL and SHA in the ledger.

## Target files

| Path | Change |
|---|---|
| `src/EconData.Core/Lake/GoldTier.cs` | `IsReady`, `GoldRebuilder` core, complete import, mean metadata, pruning, guards |
| `src/EconData.Core/Lake/{SilverTier,BronzeTier,LakePaths}.cs` | Edge branches, sanitize tests, single-pass counts |
| `src/EconData.Core/Cli/{PipelineRunner,LakeImportCommand,Arguments,LakeCommands,CliPaths}.cs` | Tier flags, counters, missing-id guards, schema path, pure helpers |
| `src/EconData.Cli/Program.cs` (+ `AssemblyInfo.cs`) | Extract `CliApp`, testable writers/factories, truthful `build-gold`/`rebuild`/`status` |
| `src/EconData.Core/Analytics/{AnalyticsService,AnalyticsConnection,LakeStatusService,ImportSummary}.cs` | Readiness, growth/correlation math, readiness-aware status, parity |
| `src/EconData.Core/Catalog/{Vectorizer,VectorStore,Document}.cs` | Completeness flag, orphan guard, model-aware hash, direct tests |
| `src/EconData.Core/Ai/{IEmbedder,OllamaEmbedder}.cs` | Add `Model` so document hashes and `dbe_embeddings` record the active embedding model |
| `src/EconData.Core/Chat/IChatAnalytics.cs` (new) | Narrow seam implemented by `AnalyticsService` for orchestrator tests |
| `src/EconData.Core/Entities/EntityResolver.cs`, `Data/{DatabaseLoader,SchemaInitializer}.cs` | Refusal propagation, migration test, read-only safety |
| `src/EconData.Core/Chat/{ChatOrchestrator,ChatToolValidator}.cs` | `IChatAnalytics`, multi-tool handling, validation |
| `src/EconData.Core/Diagnostics/DiagnosticsService.cs` | Version seam, truthful probes |
| `src/EconData.Core/Configuration/AppConfig.cs` | OS path seam, config precedence |
| `src/EconData.Web/Program.cs` | Host configuration seam, endpoint guards, production paths |
| `src/EconData.Web/Services/{PipelineJobExecutor,JobService,InMemoryLogSink,DashboardLayoutStore}.cs` | Failure mapping, cancellation, per-job logs, allowlist/validation |
| `src/EconData.Web/Components/Pages/*.razor` | Delegate to `.cs` logic, fix markup/config, guarded loads |
| `src/EconData.Web/Dashboard/*.cs` (new), `src/EconData.Web/Services/*.cs` | Widget factory, queries, autosave, poller, loaders, badge mapping |
| `scripts/verify.sh`, new `scripts/coverage.py`, new `scripts/coverage-exclusions.txt` | Coverage gate |
| `.github/workflows/ci.yml` | Run `--coverage`; keep ledger check |
| `tests/EconData.Tests/*`, `tests/EconData.Web.Tests/*` | Bug repros, gap backlog, fakes/fixtures |
| `README.md`, `CHANGELOG.md`, `EXPLAINER.md`, `docs/DEPLOY.md`, `docs/DEV_GUIDE.md`, `AGENTS.md`, `.kilo/WORKFLOW.md` | Behavior, runbook, coverage policy |
| `.kilo/work/{PLAN,PROGRESS,ISSUES}.md` | State and resolved defects |

## Definition of Done

- [ ] Every D01–D40 row is either fixed with a failing-first test, or recorded open in `ISSUES.md` with the attempted repro and evidence.
- [ ] `bash scripts/verify.sh --coverage` passes: 100% included-line, ≥90% branch, exclusions justified.
- [ ] `bash scripts/verify.sh` passes: build 0 warnings/errors, tests green, `dotnet format --verify-no-changes` clean.
- [ ] `bash scripts/verify.sh --uat` passes, or is explicitly recorded as `not run: <reason>`.
- [ ] Mutation checks for the six absence/no-op guards pass (fail before fix, pass after).
- [ ] CI is green on the pushed SHA; the run URL is in the ledger.
- [ ] `PROGRESS.md`/`ISSUES.md`/`CHANGELOG.md` are current; the plan's ledger has no `TODO`.

## UAT

Prepend `export PATH="$HOME/.dotnet:$PATH"` (the SDK is not on the default path).

```bash
# Full gate
bash scripts/verify.sh
bash scripts/verify.sh --coverage
bash scripts/verify.sh --uat          # needs a populated output/econdata.db

# Failed build must not create/capture gold
rm -rf /tmp/econdata-uat && mkdir -p /tmp/econdata-uat
export ECONDATA_LAKE_DIR=/tmp/econdata-uat/lake
export ECONDATA_SQLITE_PATH=/tmp/econdata-uat/econdata.db
dotnet run --project src/EconData.Cli -- init-db
dotnet run --project src/EconData.Cli -- lake build-gold; echo "exit=$?"   # expect 1
test ! -f /tmp/econdata-uat/lake/gold/econdata.duckdb                     # expect true

# Readiness: empty gold must not capture analytics
dotnet run --project src/EconData.Cli -- lake init                         # explicit empty gold
ECONDATA_SERVING_STORE=gold dotnet run --project src/EconData.Web         # expect nonzero exit, actionable message, no listener
# Repeat with a populated SQLite DB (e.g. ECONDATA_SQLITE_PATH=output/econdata.db):
# `auto` must still serve SQLite (overview counts > 0) while gold stays empty.

# Import runbook, verbatim from docs/DEPLOY.md, on scratch paths
dotnet run --project src/EconData.Cli -- lake import-from-sqlite --dry-run  # writes nothing
dotnet run --project src/EconData.Cli -- lake import-from-sqlite --write-silver
dotnet run --project src/EconData.Cli -- lake build-gold
dotnet run --project src/EconData.Cli -- lake status                        # gold counts equal source; aliases/memberships/derived present

# Web smoke (localhost only)
dotnet run --project src/EconData.Web
curl -s -o /dev/null -w "%{http_code}\n" http://127.0.0.1:5000/api/overview
curl -s http://127.0.0.1:5000/api/analytics/growth?metric=gdp_usd\&entity=USA\&kind=cagr
```

`extract --db`/`--gold` end-to-end requires DBnomics; if the environment is offline, record `not run: no network` and rely on the fake-source integration tests (Tier 1).

## Verification ledger

All rows start `TODO`; fill only with observed output.

| # | Deliverable | Command | Expected | Observed |
|---|---|---|---|---|
| 1 | Baseline coverage | `dotnet test EconData.slnx --collect:"XPlat Code Coverage"` | per-assembly line/branch recorded | TODO |
| 2 | Coverage gate rejects a gap | seeded uncovered line + `scripts/coverage.py` | exit 1 with `file:line` | TODO |
| 3 | Readiness guard | `--filter "FullyQualifiedName~GoldReadiness"` | fails when `IsReady` forced true | TODO |
| 4 | `--db` semantics | `--filter "FullyQualifiedName~TierFlags"` | fails when `--db` maps to gold | TODO |
| 5 | Reconcile | `--filter "FullyQualifiedName~BuildGoldReconcile"` | stale row removed; failure preserves gold | TODO |
| 6 | Import completeness | `--filter "FullyQualifiedName~ImportFromSqlite"` | full metadata parity; dry-run no-op | TODO |
| 7 | Vector orphan safety | `--filter "FullyQualifiedName~Vectorizer"` | degraded run deletes nothing | TODO |
| 8 | Growth finite | `--filter "FullyQualifiedName~Growth"` | zero base/sign change finite or omitted | TODO |
| 9 | Entity refusal | `--filter "FullyQualifiedName~EntityResolver\|FullyQualifiedName~DataTransformer"` | refused code not registered | TODO |
| 10 | Job lifecycle | `--filter "FullyQualifiedName~JobService\|FullyQualifiedName~PipelineJobExecutor"` | cancel/failure states correct | TODO |
| 11 | Widget factory | `--filter "FullyQualifiedName~WidgetFactory\|FullyQualifiedName~DashboardLayoutStore"` | all 8 types round-trip | TODO |
| 12 | Migration | `--filter "FullyQualifiedName~SchemaInitializer"` | legacy DB migrates | TODO |
| 13 | Docs | `--filter "FullyQualifiedName~DocCommandTests"` | bogus command fails | TODO |
| 14 | Full gate | `bash scripts/verify.sh --coverage` | 100% line, ≥90% branch, 0 warnings | TODO |
| 15 | UAT | `bash scripts/verify.sh --uat` | `verify: ok` | TODO |
| 16 | CI | GitHub Actions on pushed SHA | green; URL recorded | TODO |

## Out of scope

- Playwright/browser automation, JS unit tests, bUnit, or gating `.razor` markup/generated render code.
- Document ingestion (Sprint 4), new indicators, or flipping the serving default to `gold`.
- Incremental gold builds; `build-gold` is a full reconcile at current volumes.
- Rebuilding or replacing the vendored `sqlite-vec` extension.
- Cross-platform test execution; OS-specific branches are covered through pure seams on Linux.
- Rewriting the Web UI; only the enumerated defects and logic extraction.

## Open questions (recommended defaults; implementer may proceed with these)

1. **Growth undefined output**: omit points when growth is undefined (zero base, non-positive CAGR base). Recommended; keeps `GrowthPoint.Growth` non-nullable and the JSON contract finite.
2. **Per-job logs**: store the job id on each log entry and filter by it, rather than resetting the sink. Recommended; avoids losing lines that arrive late.
3. **Import staging**: stage-and-swap by default when writing; dry-run counts only. Recommended; prevents broken gold and matches `build-gold`.
4. **`build-gold` cost**: full rebuild each time. Recommended at current volumes; `--incremental` is deferred.
5. **`PipelineSummary` counters**: add `SqliteUpserted`/`GoldUpserted`; keep `ObservationsUpserted` as distinct observations persisted. Recommended; additive and non-breaking.
6. **Commit granularity**: one commit per phase on `main`. Recommended; each phase is independently verifiable.
7. **Pre-existing working tree**: `.kilo/plans/1792946522875-sprint3-closeout-plan.md` and `.kilo/work/PROGRESS.md` are modified. Commit them separately before Phase 0 so bug-fix diffs stay reviewable.

## Risks

- **Coverage theater**: 100% line is achievable by driving code without asserting behavior. Mitigate with the six mutation checks and behavior assertions for every bug repro.
- **Full-reconcile cost** grows with silver size; measure `lake build-gold` duration in UAT and revisit if it becomes the bottleneck.
- **DuckDB/SQLite parity** can pass one engine and fail the other; every analytics/lake deliverable needs both-engine tests.
- **Razor logic extraction** can drift from markup; keep components thin and add WAF route smoke tests for every page.
- **First CI run** may expose environment issues (sqlite-vec RID, SDK). Fix forward; do not weaken the gate to get green.
- **Unreproducible candidates** (D36, D40, provider-specific D22/D33): if the test cannot make them fail, document the negative result and leave the issue open rather than claiming a fix.
