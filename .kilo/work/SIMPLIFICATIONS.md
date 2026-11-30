# Simplifications

## Landed (simplify program, 2026-11-29/30)

- One persistence kernel: `BulkUpsert` + dialects replaced three upsert copies;
  `RegistryRows` + `CodeMap` replaced duplicated registry seeding and per-metric id maps.
- One derived aggregation: `AggregationSql` replaced the SQLite N+1 path; SQLite and gold
  share the CTE.
- One analytics query layer: `AnalyticsQueries.LatestSeries` replaced the duplicated
  latest CTE; `GetSeriesForEntities` is one query.
- One coverage reader: `CoverageReader` replaced the SQLite/gold copies and full-table
  materialisation.
- SQLite schema views are defined once; the v2 migration replaced vocabulary CHECK
  rebuilds.
- Page self-HTTP and `LoopbackPolicy` are deleted; Runner/Builder/Chat call services
  directly.
- CLI handlers live under `src/EconData.Cli/Commands/`; `Program.cs` is dispatch-only.

## Remaining

- **Web endpoint split (Phase 6.4 remainder).** Every `/api/*` map remains inline in
  `src/EconData.Web/Program.cs`. Next: move endpoint groups to
  `src/EconData.Web/Endpoints/*` behind one registration call; keep JSON shapes and tests
  unchanged.

## Audit 2026-11-30 - findings

- **[SIM-001] [P3] Dead `v_dated_execution_snapshot` view and a duplicated latest-series
  rule.** Evidence: `sql/sqlite/schema.sql:228-248` and `sql/duckdb/schema.sql:217-237`
  create a view with no `src/` reader (only dropped by `SchemaInitializer` and named in
  `LakeTierTests.cs:424`); `Analytics/AnalyticsQueries.cs:12-47` reimplements the
  `v_latest_metrics_snapshot` ranking (raw-first, id-desc) independently. Impact: dead
  schema in both engines plus two copies of a correctness-critical tie-break rule that can
  drift. Proposed fix: drop the dead view or make `LatestSeries` read
  `v_latest_metrics_snapshot`. Acceptance: equivalence test over raw+derived ties, or the
  view is removed with parity tests updated. Verification: Tier 2. Needs-decision: yes.
  Status: open.
- **[SIM-002] [P3] `DBnomicsExtractor` duplicates `HttpJsonFetcher`.** Evidence:
  `Extraction/DBnomicsExtractor.cs:90-117` is a line-for-line retry/parse copy of
  `Extraction/HttpJsonFetcher.cs:29-58`; FRED/EIA already use the shared helper. Impact:
  retry/redaction fixes must be made twice and DBnomics (the largest provider) misses them.
  Proposed fix: construct `HttpJsonFetcher` in the extractor and delete the private copy.
  Acceptance: extractor tests pass unchanged. Verification: Tier 0+2. Status: open.
- **[SIM-003] [P3] SQLite loader and gold mirror the registry/observation write body.**
  Evidence: `Data/DatabaseLoader.cs:39-169,172-254` mirrors
  `Lake/GoldTier.cs:130-160,194-248,252-332`: parent-link UPDATE loop, auto-register-missing
  entities, dedupe, and per-observation assembly. Impact: ~120-150 parallel lines; a change
  to either semantics must be made twice or parity drifts. Proposed fix: store-agnostic
  observation row builder and entity/parent-link seams, keeping only dialect binding in each
  store. Acceptance: parity tests green with no behavior change. Verification: Tier 0+2.
  Needs-decision: yes. Status: open.
- **[SIM-004] [P3] CLI and Web duplicate pipeline execution and already diverge on
  failures.** Evidence: `src/EconData.Cli/Commands/PipelineCommands.cs:22-28,57-81` vs
  `Web/Services/PipelineJobExecutor.cs:128-135,151-161`; CLI prints "Extraction complete"
  and returns 1, Web throws `InvalidOperationException`. Impact: selection/tier/status
  changes must be mirrored; error reporting differs by host. Proposed fix: one
  `PipelineExecution.RunAsync(selection, tiers, token)` in Core, hosts map output/errors.
  Acceptance: both hosts call it and a parity test asserts identical selection/tier/status.
  Verification: Tier 2. Needs-decision: yes. Status: open.
- **[SIM-005] [P3] CLI fatal errors go to stdout and partial runs print "Extraction
  complete".** Evidence: `src/EconData.Cli/Program.cs:37` routes stderr only for `chat`;
  `:61-69` logs fatal errors to stdout; `Commands/PipelineCommands.cs:70-71` prints the
  completion line before checking status at `:72-80`. Impact: scripts capturing stderr miss
  failures and stdout claims success on a non-zero run. Proposed fix: route Error/Fatal to
  stderr and print the completion line only on success. Acceptance: a failing extract prints
  the failure on stderr and not "Extraction complete". Verification: Tier 2. Status: open.

## Phase 2 status (2026-11-30)

- [DONE] SIM-001: removed `v_dated_execution_snapshot`; the latest-per-series rule is
  guarded by a raw/derived tie equivalence test. Commit `6737c4d`.
- [DONE] SIM-002: DBnomics now uses the shared `HttpJsonFetcher`; its duplicate retry loop
  is deleted. Commit `655787d`.
- [OPEN] SIM-003/004/005: observation-write seam, one pipeline execution contract / endpoint
  split, and CLI fatal-error stream remain.

- [DONE] SIM-005: CLI Error/Fatal go to stderr, INFO/WARN to stdout, and `extract` prints
  the completion line only on success. Evidence: `LoggingSetupTests.ConsoleErrorsRouteToStderrAndInfoToStdout`,
  `CliProgramTests.Extract_Failure_PrintsCompletionOnlyOnSuccess`; Tier 1 mutation
  (restore old ordering) failed. Commit `e5eb6ba`.

- [DONE] SIM-003: SQLite and gold observation upserts share `ObservationWrite` for
  auto-registered entity rows and observation row/timestamp formatting. Commit `4ae4ef4`.
