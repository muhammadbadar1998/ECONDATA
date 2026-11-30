# Progress

## Simplify, Clean, Speed Up, and Harden Testing — Phase 0

Plan: `.kilo/plans/1795989532983-simplify-clean-speed-testing-plan.md` -> `.kilo/work/PLAN.md`.
Branch: `refactor/simplify-speed-testing`. Tier: T2 (Phase 0).

Done:
- 0.1 baseline captured on `origin/main` @ `8f0be1f` (build, 446+167 tests, 100% coverage,
  format, 3 Playwright tests, 1M-row endpoint p50/p95, TRX timings).
- 0.2 `scripts/test-timing.py` added (accepts files or directories, prints slowest tests/classes).
- 0.3 `tests/Shared/{FakeSeriesSource,StubEmbedder,StubChatModel,StubHttpHandler,TempStore,SeededPipeline}.cs`
  linked into both test projects; 17 nested `FakeSource` copies, 3 hash/zero embedder copies,
  2 simple chat-model copies, and the duplicate HTTP handler removed.
- 0.4 `SqliteConnection.ClearAllPools` removed from 25 files; `tests/Shared/TestEnvironment.cs`
  redirects `OUTPUT_DIR`/`ECONDATA_LAKE_DIR`/`ECONDATA_LOG_DIR` to a temp dir; Playwright's
  real host sets the same; `LoggingSetup.SolutionLogPath` honors `ECONDATA_LOG_DIR`.
- 0.5 `JobServiceTests` synchronization uses `TaskCompletionSource` gates instead of polling.

Observed:
- `dotnet build EconData.slnx` -> 0 warnings / 0 errors.
- `dotnet test EconData.slnx` -> 446 Core + 168 Web pass; 3 UI skipped.
- `bash scripts/verify.sh --enforce-coverage` -> Core/Cli/Web 100.0% lines, 100.0%
  branches, `verify: ok`.
- `dotnet format EconData.slnx --verify-no-changes` -> clean.
- `grep -R ClearAllPools tests --include='*.cs'` -> 0 matches.
- After a full run, no `output/web*.log`, `output/logs/web_*.log`, or `logs/econdata.txt`
  recreated.

Next: commit Phase 0, push branch, open Draft PR, then Phase 1.

## Phase 1 — shared persistence kernel (T2/T3)

Done:
- 1.1 `Data/BulkUpsert.cs` with `BulkWriteDialect`; `DatabaseLoader.WriteRows`, `GoldTier.WriteRows`,
  and the import `Insert` now delegate to it. `grep -R "private int Upsert" src` -> 0.
- 1.2 `Data/RegistryRows.cs` + `Data/CodeMap.cs`; both stores call the shared entity/alias/
  membership/metric/synonym/source builders and load code->id maps through `CodeMap`.
- 1.3 `Aggregation/AggregationSql.cs`; `DerivedAggregator` runs it on SQLite and
  `GoldTier.Aggregate` on DuckDB. The N+1 C# aggregation and `LoadMemberships` are gone;
  `grep -R members_with_data src` -> only `AggregationSql.cs`.
- 1.4 new `StoreParityTests`, `BulkUpsertTests`, `AggregationParityTests`,
  `RegistryRowsTests`; expanded `ImportFromSqliteTests` with the mismatch path.

Observed:
- `dotnet test EconData.slnx` -> 455 Core + 168 Web pass; 3 UI skipped.
- Coverage `verify: ok` -> Core/Cli/Web 100% lines and branches.
- `dotnet format ... --verify-no-changes` -> clean.
- Perf: 200 members/24k rows, old N+1 22.1 ms -> shared CTE 19.0 ms (1.16x), target not met;
  400 members/48k rows was parity/slower. See ISSUES.md.

Next: commit Phase 1, update the Draft PR, then Phase 2.

## Phases 2-6 — analytics, schema, web, vector, wiring

Phase 2 (done): `AnalyticsQueries.LatestSeries` one CTE (ROW_NUMBER, raw wins);
`GetSeriesForEntities` one IN query; `GetOverview` one command; growth/ranking/
correlation use `v_observations_all`; ranking filters inactive/aggregate/placeholder;
self-correlation 1.0; `AnalyticsQueryParityTests` + `AnalyticsDerivedTests`.

Phase 3 (done): SQLite dead views removed; `dbe_schema_meta` v2 both stores; latest
views use ROW_NUMBER; `SchemaInitializer` backup + transactional rebuild + FK check,
no-op after v2; `Vocabulary` validation at JSON load; `SchemaParityTests`; failed
migration rollback covered.

Phase 4 (done): AppPaths, one GoldTier, WebDataClient/ChatAnswerService, direct
Runner/Builder/Chat, loopback removal, EndpointResults.DatabaseUnavailable.

Phase 5 (done): typed `CoverageReader` streaming one series at a time, one SQL shape;
Vectorizer uses it; stats.updated = changed docs; `CoverageReaderTests` (parity,
bounded points, schema-only gold error).

Phase 6 (done except Web endpoint split): `PipelineSelection` + `PipelineStatus`
shared; CLI handlers split into `src/EconData.Cli/Commands/*` with Program.cs
dispatch-only.

Phase 7 (done): CI caches + TRX timing + non-blocking perf job; Playwright auto-waiting;
tests share `TestEnvironment` and never write repo output; docs updated across README,
EXPLAINER, DEV_GUIDE, CI, AGENTS, WORKFLOW, CHANGELOG.

Final gates: `verify.sh --enforce-coverage` -> 473 Core + 170 Web, 100% lines/branches,
`verify: ok`; `verify-ui.sh` -> 3/3; `check-ledger.sh` -> ok; 3 consecutive full runs green;
no repo output/log writes. CI run 46328034252: build & test, ledger, Playwright, and
the non-blocking perf job all pass.

## Kilo tracking + append-only harness (2026-11-30)

Plan: `.kilo/plans/1795999998385-pull-in-tracking-and-append-only-harness.md`. Tier: T1.

Done:
- Landed `.kilo/plugin/append-only-work.ts` (auto-discovered), `kilo.jsonc` plan-mode
  permissions, the six-document `.kilo/WORKFLOW.md` union, and the three tracker files.
- Populated `OPTIMIZATIONS.md` (aggregation/vector perf, test polling, deferred P2-14/15),
  `SIMPLIFICATIONS.md` (landed kernel/analytics/coverage/schema/page-loopback work;
  remaining Web endpoint split), and `ABSTRACTIONS.md` (extracted boundaries; proposed
  endpoint modules).

Observed:
- Bun policy harness -> `plugin policy: ok`.
- `git diff --check` -> clean; `git status --short` -> clean.
- CI: build & test, verification ledger, and browser tests green (`<CI-run-URLs>`).
- PR: `<PR-URL>`.

Next: review/merge the Draft PR; then pick up the recorded open items in priority order
(aggregation index/CTE, vector timing, Web endpoint split).

- [2026-11-30] [DONE] CI observed on PR #11 (run 46333055498): build & test (coverage)
  1m51s, verification ledger 4s, browser tests (playwright) 1m34s all green; non-blocking
  perf report 35s green. PR URL: https://github.com/muhammadbadar1998/ECONDATA/pull/11
  (left in Draft for review, not merged).
