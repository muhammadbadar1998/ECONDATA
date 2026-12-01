# Issues

## Open

- **Vector perf before/after not captured.** The old full-materialisation path was deleted in
  Phase 5; `CoverageReader` streams one series at a time, but no 5x claim is made.
- **Aggregation perf target not met.** On a 200-member / 24k-row SQLite fixture the shared
  CTE is 19.0 ms vs 22.1 ms for the old N+1 (1.16x, target was ≥10x); at 400 members /
  48k rows the two are within noise. The query is now shared with gold and correctness is
  covered, but Phase 3/7 should add a composite `(metric_id, entity_id)` index or tune the
  CTE before claiming a speed win.

## Notes

- `JobApiTests.WaitForTerminalAsync` and `GoldConnectionPoolTests.BoundsConcurrency` still use
  a bounded `Task.Delay` polling window; they assert asynchronous API/blocking behavior where
  no in-process completion signal exists. Revisit in Phase 7 if a seam is introduced.
- Baseline test count is 614 (446 Core + 168 Web); the plan's ≥632 target is met by later
  parity/migration tests, not by keeping duplicate helpers.

## Resolved

- Duplicate test fixtures: shared support now provides `FakeSource`, `StubEmbedder`,
  `StubChatModel`, `StubHttpHandler`, `TempStore`, `SeededPipeline`.
- Tests wrote repo `output/`/`logs/`: Playwright's real host and the in-process hosts now point
  at a temp `OUTPUT_DIR`/`ECONDATA_LAKE_DIR`/`ECONDATA_LOG_DIR`.
- Global SQLite pool clears: removed; tests use unique temp paths.

## Cross-references

- [2026-11-30] The Open items above (aggregation perf, vector perf) and the bounded
  `Task.Delay` notes are tracked with next actions in `.kilo/work/OPTIMIZATIONS.md`;
  keep the two in sync and append rather than rewrite.

## Audit 2026-11-30 - A1 core data path

- **[ISS-001] [P1] Silver partition is overwritten in place.** Evidence:
  `Lake/SilverTier.cs:50-81` opens the final `.parquet` with `File.Create`, truncating the
  last good partition, then writes rows and the `.count` sidecar. Impact: an exception,
  disk-full, or kill during the write leaves a truncated partition; `ReadAsync`/`ScanRows`
  and `lake status` then fail until re-extract. Proposed fix: write to a temp file and
  atomically `File.Move(..., overwrite: true)`, sidecar after the move. Acceptance: killing
  mid-write leaves the prior partition byte-identical and readable. Verification: Tier 1+2.
  Status: open.
- **[ISS-002] [P1] Gold rebuild count gate is tautological.** Evidence:
  `Lake/GoldTier.cs:307-315`, `Data/BulkUpsert.cs:55-103` (returns attempted rows, not rows
  read back), `Lake/GoldTier.cs:618-624`, `Lake/GoldRebuilder.cs:68-78` compares that number
  to silver. Impact: gold-side dedupe/drop cannot be detected, so a shortfall still swaps.
  Proposed fix: `COUNT(*)` per metric from the stage DuckDB file. Acceptance: a seeded
  colliding key reports a mismatch and leaves live gold untouched. Verification: Tier 1+2.
  Status: open.
- **[ISS-003] [P2] SQLite registry never reconciles deletions.** Evidence:
  `Data/DatabaseLoader.cs:39-150` is INSERT-only for entities/memberships/metrics/synonyms/
  sources, while `Lake/GoldRebuilder.cs:61-90` rebuilds gold from a fresh file. Impact:
  keys removed from `config/*.json` persist in SQLite forever; stale memberships keep
  feeding aggregates and SQLite diverges from a rebuilt gold. Proposed fix: delete natural
  keys absent from config in the same transaction as the upsert (or document append-only).
  Acceptance: removing a synonym/membership and rerunning removes it and matches rebuilt
  gold. Verification: Tier 1+2. Needs-decision: yes (reconcile vs append-only). Status: open.
- **[ISS-004] [P2] Derived-aggregation failure is not isolated per metric.** Evidence:
  `Cli/PipelineRunner.cs:360-390` runs every opt-in aggregate in one try and the catch marks
  all codes failed; `Aggregation/DerivedAggregator.cs:42-62` stops at the first throw.
  Impact: one bad metric skips aggregation for healthy metrics and reports false failures.
  Proposed fix: try/catch and one outcome per metric. Acceptance: injecting one failure
  still writes derived rows for the others. Verification: Tier 1. Status: open.
- **[ISS-005] [P3] Bronze partial file breaks `lake status`.** Evidence:
  `Lake/BronzeTier.cs:58-62,149` writes in place; `Analytics/LakeStatusService.cs:57-61`
  and `Lake/BronzeTier.cs:111-125` open every partition with no guard. Impact: one failed
  write makes the whole status page/endpoint throw. Proposed fix: atomic temp+move; skip or
  quarantine unreadable files. Acceptance: exception mid-write still yields a successful
  status that names the corrupt metric. Verification: Tier 1+2. Needs-decision: yes
  (quarantine policy). Status: open.
- **[ISS-006] [P3] Cross-store partial outcome is misreported.** Evidence:
  `Cli/PipelineRunner.cs:216-236` commits and counts SQLite rows before the gold upsert;
  a gold throw at `:257-261` marks the metric Failed. Impact: run summary/audit disagree
  with persisted state; a retry cannot distinguish persisted halves. Proposed fix: record
  per-tier outcomes (e.g. PartiallySucceeded) or stage both stores. Acceptance: injected
  gold failure reports SQLite-committed rows and an explicit gold failure. Verification:
  Tier 2. Needs-decision: yes. Status: open.
- **[ISS-007] [P4] Durability edges: entity registration is a separate transaction, stale
  stage DuckDB files are never swept.** Evidence: `Data/DatabaseLoader.cs:199-209` then
  `:229-234`, `Lake/GoldTier.cs:277-312`; `Lake/GoldRebuilder.cs:61,97-101`,
  `Lake/GoldTier.Import.cs:27-57` clean only in `finally`. Impact: a failed observation
  write leaves auto-registered entities; SIGKILL leaves `econdata.rebuild.*` /
  `.econdata-import-*` files forever. Proposed fix: one transaction for registration plus
  observations, and sweep stale stage files on startup. Acceptance: forced failure leaves
  no new entity rows; pre-seeded stale stages are removed. Verification: Tier 1+2.
  Needs-decision: yes. Status: open.

## Audit 2026-11-30 - A2 schema and migrations

- **[ISS-008] [P2] Fresh schema enforces vocabulary CHECKs that the v1->v2 migration
  removes.** Evidence: `sql/sqlite/schema.sql:26-27,56-57` retain CHECKs for
  `entity_type`/`category`/`frequency`; `Data/SchemaInitializer.cs:97-136` rebuilds without
  them; `Configuration/Vocabulary.cs:3-6` says validation is code-side. Impact: a fresh DB
  rejects a Vocabulary value that a migrated DB accepts, so the documented config-only path
  differs by install age. Proposed fix: drop the three CHECKs (or converge fresh/migrated
  via a rebuild). Acceptance: a value added to `Vocabulary` inserts on a fresh DB and the
  DDL has no vocabulary CHECK. Verification: Tier 2. Needs-decision: yes. Status: open.
- **[ISS-009] [P2] `check-db` reports a false green.** Evidence:
  `Data/SchemaInitializer.cs:247-257` reads the version and counts `dbe_%` tables but
  returns true on `integrity_check=ok` alone; `Diagnostics/DiagnosticsService.cs:104-124`
  trusts it. Impact: `schema_version=1` or a dropped required table/view still prints
  "Database OK" and exits 0 while serving is broken. Proposed fix: require
  `version == CurrentSchemaVersion` and an expected object set with a named missing object.
  Acceptance: version-1 or dropped-view DB fails `check-db`/`doctor`. Verification: Tier 1+2.
  Status: open.
- **[ISS-010] [P2] Schema parity test compares names and columns only.** Evidence:
  `tests/EconData.Tests/SchemaParityTests.cs:56-122` ignores constraints, defaults, FKs,
  sequences, and indexes. Impact: the fresh-vs-migrated CHECK drift (ISS-008) and DuckDB's
  missing indexes cannot fail CI. Proposed fix: compare constraints and intended indexes,
  and assert fresh-init equals migrated-to-v2 schema fingerprints. Acceptance: injecting a
  one-engine constraint drift fails the test. Verification: Tier 1. Status: open.

## Audit 2026-11-30 - A3/A8 query path and cache

- **[ISS-011] [P1] `GetSeriesForEntities` labels every row raw.** Evidence:
  `Analytics/AnalyticsService.cs:223` selects `o.source_kind` but `:238` calls
  `Series(reader, withSourceKind: false)`, while `GetSeries` at `:204` labels derived rows.
  Impact: aggregate entity series are served as `"raw"`; the parity test misses it because
  both stores share the bug. Proposed fix: pass `withSourceKind: true`. Acceptance: an
  aggregate entity returns `SourceKind == "derived"` from both methods. Verification: Tier 1.
  Status: open.
- **[ISS-012] [P1] `ReadThroughCache.Invalidate` serves pre-invalidation in-flight data.**
  Evidence: `Web/Services/ReadThroughCache.cs:50-52` joins `_inflight`; `:60-67` clears only
  `_cache`; `:94-105` still completes the old task to all waiters. Impact: a caller that
  starts after a pipeline-completion invalidation can receive pre-pipeline aggregates.
  Proposed fix: clear/abandon `_inflight` on invalidation or key it by generation.
  Acceptance: a gated test where the second caller starts after Invalidate observes a fresh
  factory call. Verification: Tier 1. Status: open.

## Audit 2026-11-30 - A4 store parity

- **[ISS-013] [P2] Ranking/series order is nondeterministic on ties.** Evidence:
  `Analytics/AnalyticsService.cs:311-312,539` order by value only; `:193,227` order by
  `start_date` only across a raw+derived `UNION ALL`. Impact: equal values or same-date
  raw/derived rows can order differently between SQLite and DuckDB. Proposed fix: append
  `entity_code`/`source_kind`, `end_date`, `id`. Acceptance: tie fixtures match across both
  engines. Verification: Tier 1. Status: open.
- **[ISS-014] [P2] Import parity ignores numeric payloads.** Evidence:
  `Lake/GoldTier.cs:677-682`, `Analytics/ImportSummary.cs:40-41` compare natural keys and
  counts only. Impact: a wrong `val`/`member_count`/`covered_count` still reports
  `IsMatch=true` and swaps into live gold. Proposed fix: include values or a per-table
  checksum. Acceptance: corrupting one derived value reports a mismatch and leaves gold
  untouched. Verification: Tier 1+2. Needs-decision: yes. Status: open.

## Audit 2026-11-30 - A5 extraction and transform

- **[ISS-015] [P1] Non-finite values are persisted.** Evidence:
  `Transform/DataTransformer.cs:142` filters only NaN; `"Infinity"` and `"1e999"` parse to
  `+Inf` and reach `ObservationRecord.Val` (`Data/Records.cs:27`) with no finite check after
  `UnitNormalizer`. Impact: infinite values corrupt growth/ranking/correlation. Proposed
  fix: `double.IsFinite` before the record and after normalization, counting skipped rows.
  Acceptance: Infinity/overflow inputs produce no record and increment `skipped`.
  Verification: Tier 1. Status: open.
- **[ISS-016] [P2] Permanent HTTP failures are retried and retry logic is duplicated.**
  Evidence: `Extraction/HttpJsonFetcher.cs:37,55` retries every non-2xx via
  `EnsureSuccessStatusCode`, as does `Extraction/DBnomicsExtractor.cs:98,114`; no
  `Retry-After`. Impact: 400/401/403/404 cost three attempts with backoff and cannot be
  told apart from transient errors; DBnomics bypasses the shared fetcher. Proposed fix:
  retry only 408/429/5xx and JSON errors, type permanent failures with the status, honor
  `Retry-After`, and reuse `HttpJsonFetcher`. Acceptance: 400 calls once, 500 three times,
  429 waits per header. Verification: Tier 1. Needs-decision: yes. Status: open.
- **[ISS-017] [P3] Caller cancellation is treated as a transient request failure.**
  Evidence: `Extraction/HttpJsonFetcher.cs:37-45`, `Extraction/DBnomicsExtractor.cs:98-106`
  catch `TaskCanceledException` without checking the caller token. Impact: deliberate
  cancellation logs a warning and can retry. Proposed fix: `ThrowIfCancellationRequested`
  in the catch and treat only timeout-derived cancellations as transient. Acceptance:
  cancelling mid-request throws `OperationCanceledException` with one handler call and no
  warning. Verification: Tier 1. Status: open.
- **[ISS-018] [P3] Period/value length mismatch truncates silently.** Evidence:
  `Transform/DataTransformer.cs:133` takes `Math.Min` with no warning or skipped count.
  Impact: misaligned provider arrays lose observations with no diagnostic. Proposed fix:
  warn with metric/entity and both counts, and count the discrepancy. Acceptance: 3 periods
  / 2 values emits a warning naming the counts. Verification: Tier 1. Needs-decision: yes.
  Status: open.
- **[ISS-019] [P3] `RegisterUnknown` overwrites a curated entity name.** Evidence:
  `Entities/EntityResolver.cs:88-90` unconditionally replaces `_entityNames[code]` and binds
  the provider alias. Impact: a provider code collision can rename a curated entity and
  conflate two entities. Proposed fix: on an existing canonical code, reuse it without
  overwriting the name and only add an alias mapping to the same canonical. Acceptance:
  `RegisterUnknown` for `usa` leaves "United States". Verification: Tier 1. Needs-decision:
  yes. Status: open.
- **[ISS-020] [P3] Alias DB errors fall through to unknown registration.** Evidence:
  `Entities/EntityResolver.cs:107-124` swallows any `SqliteException` and returns null;
  `:51-66` and `DataTransformer.cs:107` then treat the code as unknown. Impact: a transient
  lock/schema error can register a phantom entity or drop a commodity series. Proposed fix:
  distinguish no-row from query failure, propagate or skip with a warning, and cache misses.
  Acceptance: a throwing alias query does not register the code. Verification: Tier 1.
  Needs-decision: yes. Status: open.

## Audit 2026-11-30 - A6 config and catalog

- **[ISS-021] [P1] CPTPP membership references `CL` but the canonical entity is `CHL`.**
  Evidence: `config/entities.json:2944` lists `"CL"`; the canonical entity is `CHL` at
  `config/entities.json:235`; `Data/RegistryRows.cs:36-42` silently drops unknown members.
  Impact: CPTPP aggregates omit Chile and `EntitySeedTests.LoadsExpectedCounts` blesses the
  raw count while fewer rows load. Proposed fix: change to `CHL` and cross-validate
  membership references at load. Acceptance: every member resolves and CPTPP contains
  `CHL`. Verification: Tier 0+1. Status: open.
- **[ISS-022] [P2] Catalog/entity validation gaps.** Evidence:
  `Configuration/MetricsCatalog.cs:19-23,47-84` never rejects duplicate or empty metric
  codes, never validates `provider`, and parses `unit_normalization` lazily;
  `Entities/EntitySeed.cs:57-70` validates only `entity_type`. Impact: duplicate codes
  silently drop metrics, a typo provider becomes repeated 404s, empty `indicator_code` and
  malformed expressions load zero rows, and duplicate aliases/orphan memberships silently
  last-win or drop. Proposed fix: validate ids/providers/required fields, pre-parse unit
  expressions, and reject duplicate aliases plus unresolved references. Acceptance: each
  invalid fixture throws an `InvalidDataException` naming the entry. Verification: Tier 1.
  Status: open.
- **[ISS-023] [P2] `aggregation` is an unvalidated closed vocabulary.** Evidence:
  `Configuration/MetricDefinition.cs:24`; `MetricsCatalog.cs:47-84` never checks it;
  `Aggregation/DerivedAggregator.cs:50-53` silently skips anything not sum/mean; SQLite
  `schema.sql:171` has a CHECK the DuckDB schema lacks. Impact: `"summ"` loads, is stored,
  and silently produces no derived rows. Proposed fix: add `Vocabulary.Aggregations` and
  validate at load; align the CHECK. Acceptance: invalid aggregation throws with the allowed
  set. Verification: Tier 1. Needs-decision: yes. Status: open.
- **[ISS-024] [P2] Documented config keys are no-ops.** Evidence:
  `Configuration/PipelineSettings.cs:8-11` and `MetricsCatalog.cs:12,43` are never read in
  `src/` (only tests); `AppConfig.cs:46,74` parses `RAG_RECENT_POINTS` but
  `Cli/Commands/PipelineCommands.cs:101` uses `Vectorizer.DefaultRecentPoints`; docs claim
  both work (`docs/DEV_GUIDE.md:193`, `EXPLAINER.md:223`). Impact: editing
  `pipeline_settings` or `RAG_RECENT_POINTS` silently changes nothing. Proposed fix: consume
  them or remove from config/docs/example. Acceptance: a test observes the bound/recent
  points, or the keys are gone. Verification: Tier 1+2. Needs-decision: yes. Status: open.

## Audit 2026-11-30 - A7 CLI and pipeline

- **[ISS-025] [P2] CLI has no cancellation wiring.** Evidence: `src/EconData.Cli/Program.cs:12`
  calls `RunAsync` with no CTS/`CancelKeyPress`; `:66-69` does not catch
  `OperationCanceledException`; tokens are dropped in
  `Commands/PipelineCommands.cs:68-69,101`, `ChatCommands.cs:48`, `LakeCommands.cs:92-99`.
  Impact: Ctrl+C hard-kills mid-write, leaving truncated Bronze/Silver partitions
  (`Lake/SilverTier.cs:53`, `BronzeTier.cs:149`) and orphan rebuild stages
  (`GoldRebuilder.cs:97-101` finally does not run). Proposed fix: install a CTS in `Main`,
  thread it through every command, catch cancellation and return 130, and use atomic tier
  writes. Acceptance: SIGINT mid-extract leaves no partial partition/stage and exits 130.
  Verification: Tier 2. Needs-decision: yes. Status: open.
- **[ISS-026] [P2] `--dry-run` is accepted globally but ignored by `extract`.** Evidence:
  `src/EconData.Cli/CliCommands.cs:40` accepts it; the only consumer is
  `Commands/LakeCommands.cs:93`; `PipelineCommands.cs:30-82` never reads it. Impact:
  `extract --dry-run` writes the DB/lake. Proposed fix: reject the flag on commands that do
  not implement preview (exit 2) or implement a true no-write preview. Acceptance: no side
  effects for `extract --dry-run`. Verification: Tier 2. Needs-decision: yes. Status: open.
- **[ISS-027] [P3] CLI argument validation gaps.** Evidence:
  `Core/Cli/Arguments.cs:26-45` accepts any flag, allows null values, treats bare `--` as a
  flag, and last-wins repeats; `Commands/SupportCommands.cs:41-54` skips null overrides;
  `Commands/LakeCommands.cs:24` then runs the wrong subcommand. Impact: typos and missing
  values silently target defaults, and `lake -- import-from-sqlite` resolves `status`.
  Proposed fix: per-command allowlists and required values, real `--` handling, exit 2 on
  misuse. Acceptance: unknown flag/missing value/wrong separator exits 2 with no writes.
  Verification: Tier 2. Needs-decision: yes. Status: open.

## Audit 2026-11-30 - A8 Web API and services

- **[ISS-028] [P2] In-memory log sink never clears the job tag.** Evidence:
  `Web/Services/InMemoryLogSink.cs:19,28`; `Services/JobService.cs:59` calls `BeginJob` but
  never ends it; `Web/Program.cs:287-291` filters by tag. Impact: every post-job HTTP or
  background line is attributed to the finished job, evicting real output from the
  500-entry ring. Proposed fix: `EndJob()` cleared in the job `finally`. Acceptance:
  post-job lines are absent from `Snapshot(jobId)`. Verification: Tier 1. Status: open.
- **[ISS-029] [P2] `JobService` leaks its CTS and is not cancelled/awaited on shutdown.**
  Evidence: `Web/Services/JobService.cs:20,58` overwrites `_cts` without disposing; `:99`
  assigns `_runningTask` but never reads it; `Web/Program.cs:149` only disposes logging.
  Impact: per-job CTS leak, and a running pipeline can keep writing during host teardown.
  Proposed fix: dispose the prior/terminal CTS and cancel+await the task on
  `ApplicationStopping`. Acceptance: disposing the service during a blocking job cancels
  and completes it. Verification: Tier 1+2. Needs-decision: yes. Status: open.
- **[ISS-030] [P3] CSV export does not quote CR/LF or neutralize formulas.** Evidence:
  `Web/Services/CsvExport.cs:32-42` quotes only for `,`/`"`; values from `Unit`,
  `PeriodStr`, `SourceKind` can contain newlines or start with `= + - @`. Impact: malformed
  rows and CSV formula injection when opened in Excel/Sheets. Proposed fix: quote CR/LF and
  prefix formula-leading fields or document data as trusted. Acceptance: newline unit stays
  one logical row; `=cmd` is neutralized. Verification: Tier 1. Needs-decision: yes.
  Status: open.
- **[ISS-031] [P3] `POST /api/jobs` returns a 404 `Location`.** Evidence:
  `Web/Program.cs:279` points at `/api/jobs/{id}` but only `/api/jobs/current` (`:282`) and
  `/api/jobs/{id}/log` (`:287`) exist. Impact: clients following the 202 header fail.
  Proposed fix: point at `/api/jobs/current` or add `GET /api/jobs/{id}`. Acceptance:
  following the header returns 200 with the matching id. Verification: Tier 2.
  Needs-decision: yes. Status: open.
- **[ISS-032] [P3] Read/export endpoints ignore `RequestAborted`.** Evidence:
  `Web/Program.cs:181-259` never passes a token despite the read methods accepting one;
  `Services/CsvExport.cs:11` has no token. Impact: disconnected clients keep querying and
  writing a dead response. Proposed fix: thread `http.RequestAborted` through reads and
  check per CSV row. Acceptance: a pre-cancelled token throws. Verification: Tier 1+2.
  Status: open.
- **[ISS-033] [P4] Source-gen JSON context is incomplete.** Evidence:
  `Web/Services/ApiJsonContext.cs:12-39` omits `List<CorrelationResult>` (returned by
  `AnalyticsService.GetCorrelation`) and `LogEntry[]` (empty log branch at
  `Web/Program.cs:290`); `Program.cs:137-139` silently falls back to reflection. Impact:
  the "source-gen complete" claim is false and trimming/AOT would break those responses.
  Proposed fix: add both `JsonSerializable` shapes. Acceptance: serializing with only
  `ApiJsonContext.Default` works. Verification: Tier 1. Status: open.

## Audit 2026-11-30 - A9 Blazor UI

- **[ISS-034] [P1] Corrupt dashboard layouts are reset and then overwritten.** Evidence:
  `Web/Services/DashboardLayoutStore.cs:41-47` collapses corrupt JSON/IO/validation to
  `DefaultLayout()`; `Components/Pages/Builder.razor:258` never sees an error, and
  `:715-736` autosaves the defaults on the next change. Impact: the only copy of a user's
  dashboard is silently lost with no backup. Proposed fix: report recovery, rename the
  corrupt file to `.corrupt-<utc>.bak`, and suppress autosave until acknowledged.
  Acceptance: invalid JSON shows a warning, preserves the backup, and does not overwrite.
  Verification: Tier 2 + `verify-ui.sh`. Needs-decision: yes. Status: open.
- **[ISS-035] [P1] Removing the last widget creates an unsavable dashboard.** Evidence:
  `Builder.razor:661-684` allows removing the last widget and `:141-144` renders an empty
  state, but `DashboardLayoutStore.cs:90-93` rejects zero widgets; `Builder.razor:755-771`
  then fails every autosave and never clears `_dirty`. Impact: the empty state cannot be
  saved and reload reverts the layout. Proposed fix: allow an empty widget list (keep the
  default only for a missing file) or confirm/debounce the last removal. Acceptance: remove
  all widgets, save succeeds, reload shows the empty state. Verification: Tier 2 +
  `verify-ui.sh`. Needs-decision: yes. Status: open.
- **[ISS-036] [P2] Runner disposes the refresh gate while refreshes are in flight.**
  Evidence: `Components/Pages/Runner.razor:249,267-287` uses fire-and-forget refreshes and
  an untokened `SemaphoreSlim.WaitAsync`; `:496-500` disposes the gate while
  `JobService.cs:97,153` can still raise `Changed`. Impact: navigating away mid-job causes
  `ObjectDisposedException` and unobserved task faults, and can call `InvokeAsync` after
  circuit teardown. Proposed fix: disposed flag plus CTS, tokenised `WaitAsync`, drain or
  cancel fire-and-forget tasks before disposing. Acceptance: navigate away mid-run without
  disposed/disconnected exceptions. Verification: Tier 2. Status: open.
- **[ISS-037] [P3] Builder dashboard import can finish after disposal and is never
  retried.** Evidence: `Builder.razor:288-297` writes `_module`/`_selfRef` after an `await`
  with no disposal check; `:790-808` no-ops if the module is still null; `:810-839` sets a
  sticky `_softError` that is never cleared. Impact: leaks a loaded module on navigation,
  and one transient asset failure disables the dashboard for the session. Proposed fix:
  re-check disposal after import, dispose anything created late, and retry from refresh or
  a banner button. Acceptance: blocked `dashboard.js` recovers via Retry without reload.
  Verification: Tier 2 + `verify-ui.sh`. Status: open.
- **[ISS-038] [P3] Overview hides lake/freshness failures as loading/empty.** Evidence:
  `Overview.razor:139-162` catches and only logs, leaving `_lake` null ("Loading...") and
  `_freshness` null ("No freshness data"). Impact: errors are indistinguishable from
  loading or a true empty result, with no retry. Proposed fix: per-section error state and
  Retry. Acceptance: a forced lake failure shows an error, not "Loading...". Verification:
  Tier 2 + `verify-ui.sh`. Status: open.
- **[ISS-039] [P3] Data-failure pages have no retry.** Evidence: `Metrics.razor:74-86`,
  `Runs.razor:70-82`, `Lake.razor:111-123` only set `_error` and render a warning.
  Impact: a transient lock during a rebuild requires a full page reload. Proposed fix: a
  shared error banner with an `EventCallback` retry that re-invokes the loader.
  Acceptance: a transient failure recovers on Retry. Verification: Tier 2 +
  `verify-ui.sh`. Status: open.
- **[ISS-040] [P3] Form labels are not programmatically associated and the progress bar
  lacks ARIA values.** Evidence: `DebouncedSearchBox.razor:1` (no id/label),
  `ChatComposer.razor:3` (no `for`), `Data.razor:18-29`, `Runner.razor:45-46` and
  `:124-126` (no `aria-valuenow/min/max`), `Builder.razor:43-129`, `NavMenu.razor:7`.
  Impact: screen readers announce unnamed controls and no progress value. Proposed fix: add
  `id`/`for` or `aria-label`, and bind the progress ARIA values. Acceptance: axe/accessibility
  snapshot reports no unlabeled controls on `/data`, `/entities`, `/chat`, `/runner`,
  `/builder`. Verification: Tier 2 + `verify-ui.sh`. Status: open.
- **[ISS-041] [P3] Multi-tab dashboard edits silently clobber each other.** Evidence:
  `Builder.razor:258` loads the layout once and `:715-736` autosaves the whole snapshot;
  `DashboardLayoutStore.cs:50-76` writes unconditionally. Impact: the tab with stale state
  overwrites the other tab's saved changes. Proposed fix: a persisted revision with
  compare-and-swap under the store gate and a conflict affordance. Acceptance: the second
  save returns a conflict and leaves the file unchanged. Verification: Tier 2.
  Needs-decision: yes. Status: open.

## Audit 2026-11-30 - A10 AI, RAG, vector

- **[ISS-042] [P2] RAG has no relevance floor, so `NoContextAnswer` is unreachable.**
  Evidence: `Rag/RagAnswerer.cs:60-72,106-112` short-circuits only on `docs.Count == 0`;
  `Catalog/VectorStore.cs:156-186` returns the `k` nearest rows with no distance cutoff.
  Impact: once any embedding exists, an unrelated question still builds a full prompt and
  pays an LLM call; the documented "catalog does not cover that" path never runs. Proposed
  fix: a configurable minimum similarity threaded through `Search`/`RetrieveAsync`.
  Acceptance: a below-threshold query returns `NoContextAnswer` with zero LLM calls.
  Verification: Tier 1+2. Needs-decision: yes. Status: open.
- **[ISS-043] [P2] Vectorization discards all successful batches when any batch fails.**
  Evidence: `Catalog/Vectorizer.cs:249-285` accumulates `allVectors` and calls
  `_store.Upsert` only after every batch; the catch returns zero embedded. Impact: a
  transient failure on the last batch loses the paid embeddings for all earlier batches and
  re-embeds the whole change set. Proposed fix: upsert each successful batch and report the
  persisted count. Acceptance: a second-batch failure keeps batch one and the retry only
  embeds the remainder. Verification: Tier 1+2. Needs-decision: yes. Status: open.
- **[ISS-044] [P2] Chat intent classification swallows cancellation and connectivity
  failures.** Evidence: `Chat/ChatOrchestrator.cs:92-112` catches `Exception` and defaults to
  Subjective; `:213` converts cancellations into tool failures; `Web/Services/
  ChatAnswerService.cs:29-36` maps only `LLMException`/`EmbeddingException`. Impact:
  cancellation is not honored, and with Ollama down the user gets a misleading embedding
  error after a wasted retry loop. Proposed fix: rethrow when the caller token is signalled
  and surface connectivity failures directly. Acceptance: cancellation propagates;
  unreachable LLM returns an actionable error. Verification: Tier 1. Status: open.
- **[ISS-045] [P3] Caller cancellation is retried and converted to backend exceptions.**
  Evidence: `Ai/OllamaEmbedder.cs:137-148`, `Ai/LLMClient.cs:183-193` treat both timeout and
  caller cancellation as retryable. Impact: an explicit cancel becomes
  `EmbeddingException`/`LLMException`. Proposed fix: separate caller and timeout tokens and
  rethrow `OperationCanceledException` without retry. Acceptance: cancelling mid-retry makes
  no further HTTP calls. Verification: Tier 1. Status: open.
- **[ISS-046] [P3] Embedding dimension mismatch is retried and unactionable.** Evidence:
  `Ai/OllamaEmbedder.cs:202-208` message omits the model and fix; `OllamaEmbedderTests.cs:
  76-88` codifies three attempts. Impact: a wrong-dimension model costs three round trips
  and does not tell the user to switch models or rebuild the vec table. Proposed fix:
  classify dimension mismatch as non-retryable with model, expected/actual, and remediation.
  Acceptance: one request fails with that message. Verification: Tier 1. Status: open.
- **[ISS-047] [P3] No output-token or context budget on LLM requests.** Evidence:
  `Ai/LLMClient.cs:59-76` sends no `max_tokens`; `Rag/RagAnswerer.cs:74-92` concatenates
  every document with no length cap; history is capped by turns only. Impact: unbounded
  cost/latency and context-window overflows. Proposed fix: configurable `max_tokens` and a
  context character/token budget. Acceptance: serialized payload is bounded and an
  oversized context is truncated. Verification: Tier 2. Needs-decision: yes. Status: open.
- **[ISS-048] [P3] `sqlite-vec` load failures are unwrapped in the store path.** Evidence:
  `Catalog/VectorStore.cs:188-193` calls `LoadExtension` with no guard; only the CLI wraps
  it (`src/EconData.Cli/Commands/PipelineCommands.cs:109-118`). Impact: Web/chat surfaces a
  raw `SqliteException`/`DllNotFoundException` with no path or remediation. Proposed fix:
  wrap with an actionable exception naming the resolved path and env var, reused by CLI and
  Web. Acceptance: a missing extension yields that message. Verification: Tier 2.
  Status: open.
- **[ISS-049] [P4] 768-dim is enforced only in `OllamaEmbedder`, not at persistence.**
  Evidence: `VectorStore.cs:67-123,156-186` and `DocumentFormatting.cs:88-97` accept any
  length. Impact: a custom/stub embedder can persist/query wrong-length vectors and fail
  inside sqlite-vec. Proposed fix: assert `EmbeddingDim` in `Upsert`/`Search`. Acceptance:
  a 3-dim vector throws with both dimensions before any SQL. Verification: Tier 1.
  Status: open.

## Audit 2026-11-30 - A11 diagnostics and logging

- **[ISS-050] [P2] A missing snapshot view is only a warning.** Evidence:
  `Diagnostics/DiagnosticsService.cs:110-119` treats `ReadViewSql` returning `""` as
  `Diagnosis.Warn`; `src/EconData.Cli/Commands/DatabaseCommands.cs:116` exits nonzero only
  on blockers. Impact: dropping `v_latest_metrics_snapshot` breaks analytics while `doctor`
  exits 0. Proposed fix: distinguish a missing view (Blocker, run init-db) from an
  unrecognized shape (Warn). Acceptance: a dropped view exits 1. Verification: Tier 1+2.
  Needs-decision: yes. Status: open.
- **[ISS-051] [P2] HTTP errors on filtered/static paths are never logged.** Evidence:
  `Web/Program.cs:157-168` logs only when `HttpLogFilter.ShouldLog(path)`; `HttpLogFilter.cs:
  9-16` drops `/api/jobs` and static paths regardless of status. Impact: 500s on the job
  endpoints and assets are invisible. Proposed fix: log whenever status >= 400. Acceptance:
  a forced 500 on `/api/jobs/current` emits one HTTP line. Verification: Tier 2.
  Status: open.
- **[ISS-052] [P3] `doctor` resolves the lake from the process CWD.** Evidence:
  `Diagnostics/DiagnosticsService.cs:169` uses `Directory.GetCurrentDirectory()`, unlike
  `Configuration/AppPaths.cs:34` and the CLI commands. Impact: running from another
  directory reports a wrong/missing lake. Proposed fix: resolve via `CliPaths.Root()`.
  Acceptance: results are identical from `/tmp` and the repo root. Verification: Tier 2.
  Status: open.
- **[ISS-053] [P3] No gold<->SQLite parity/staleness check in `doctor`.** Evidence:
  `Diagnostics/DiagnosticsService.cs:167-199` checks only readiness; the parity helper is
  private and unused (`Lake/GoldTier.cs:659-686`); `AnalyticsService.cs:37-47` serves any
  ready gold. Impact: drifted/stale gold passes `doctor`. Proposed fix: add a parity or
  freshness check with a repair command. Acceptance: a modified gold observation produces
  a non-Pass check. Verification: Tier 1+2. Needs-decision: yes. Status: open.
- **[ISS-054] [P3] In-memory job logs drop exception detail.** Evidence:
  `Web/Services/InMemoryLogSink.cs:21-28` uses only `FormattedMessage`; pipeline failures
  log via `_logger.Error(ex, ...)` (`Cli/PipelineRunner.cs:259`). Impact: the Runner log
  shows "Error extracting metric" with no reason. Proposed fix: append
  `Exception?.ToString()` or add a detail field. Acceptance: a failed metric shows the
  exception. Verification: Tier 2. Status: open.
- **[ISS-055] [P3] Web startup does not validate catalogs and unknown log levels fall back
  silently.** Evidence: `Web/Program.cs:59-60` registers lazy catalog singletons and only
  forces `AnalyticsService` at `:151`; `Logging/LoggingSetup.cs:140` maps unknown levels to
  Info. Impact: invalid/missing config fails on the first request, and a `LOG_LEVEL` typo
  silently changes verbosity. Proposed fix: resolve required singletons before `Run` and
  warn/reject unknown levels. Acceptance: a missing metrics file fails startup; `INOF` warns.
  Verification: Tier 2. Needs-decision: yes. Status: open.
- **[ISS-056] [P3] Dated log file is unbounded and file targets use an unbounded async
  queue.** Evidence: `Logging/LoggingSetup.cs:63-69` has no archive limit and fixes the date
  at build; `:124-128` uses `OverflowAction.Grow`. Impact: long-running Web disk/memory
  growth. Proposed fix: size/date rollover and a bounded overflow action. Acceptance:
  sustained logging rolls/limits the file. Verification: Tier 2. Needs-decision: yes.
  Status: open.

## Audit 2026-11-30 - A12 tests, scripts, CI

- **[ISS-057] [P3] Wall-clock test always waits ~3 s and can flake.** Evidence:
  `tests/EconData.Tests/DiagnosticsServiceTests.cs:182-185` asserts `< 6 s` against a
  hardcoded 3 s probe (`Diagnostics/DiagnosticsService.cs:270-273`). Impact: slowest Core
  test plus CI timing flake. Proposed fix: inject the probe timeout/`TimeProvider` and
  assert token firing. Acceptance: the test runs < 0.5 s and fails if the timeout is
  removed. Verification: Tier 1. Status: open.
- **[ISS-058] [P3] Web test fixture leaks temp gold directories.** Evidence:
  `tests/EconData.Web.Tests/WebAppFixture.cs:56-79` creates
  `temp/econdata-web-gold-<guid>` and deletes only the SQLite suffixes. Impact: `/tmp`
  accumulates every run. Proposed fix: use `TempStore` and dispose the gold pool/dir.
  Acceptance: no `econdata-web-gold-*` remain after a suite. Verification: Tier 2.
  Status: open.
- **[ISS-059] [P3] CI jobs have no timeout.** Evidence: `.github/workflows/ci.yml:16-128`
  sets no `timeout-minutes`. Impact: a hung test/Playwright wait burns up to the 360-minute
  default. Proposed fix: per-job timeouts (build 30, ledger 5, ui 30, perf 20).
  Acceptance: every job is bounded. Verification: Tier 4. Status: open.
- **[ISS-060] [P4] Test-script/CI polish: Playwright cache key hashes non-existent
  `package*.json`, `measure.sh` pins port 5199, and `verify.sh --uat` has no cleanup trap.**
  Evidence: `ci.yml:102` vs `tests/EconData.Web.Playwright/*.csproj:10`; `perf/measure.sh:
  19,41-67`; `verify.sh:72-73` with no trap unlike `measure.sh:46-52`. Impact: stale cache
  keys, occupied-port flakes/180 s waits, and leaked `/tmp` scratch. Proposed fix: hash the
  csproj, pick an ephemeral/early-fail port, add `trap ... EXIT`. Verification: Tier 2.
  Status: open.

## Audit 2026-11-30 - A13 docs and config drift

- **[ISS-061] [P2] `auto` serving is documented as "file exists", but the code requires a
  ready gold file.** Evidence: `README.md:254`, `EXPLAINER.md:210`; code
  `Analytics/AnalyticsService.cs:46-47` and `Lake/GoldTier.cs:48-54` require schema plus at
  least one observation. Impact: a `lake init`-only install is told `auto` uses gold when it
  actually falls back to SQLite. Proposed fix: document "ready (schema + >=1 observation)".
  Acceptance: README/EXPLAINER match `IsReady`/`UsesGold`. Verification: Tier 3. Status:
  open.
- **[ISS-062] [P3] Deployment runbook scale numbers are stale.** Evidence:
  `docs/DEPLOY.md:52` says 9 metrics/~75k observations, `:76` ~1,892 documents; the catalog
  has 46 metrics (`config/metrics.json`, `README.md:17`). Proposed fix: current figures or a
  reference to the catalog. Acceptance: no contradicting counts. Verification: Tier 3.
  Status: open.
- **[ISS-063] [P3] EXPLAINER documents `aggregation: "weighted"`, which the code ignores.**
  Evidence: `EXPLAINER.md:105` vs `Aggregation/DerivedAggregator.cs:50-54` (sum/mean only)
  and `README.md:389`/`docs/DEV_GUIDE.md:336`. Proposed fix: remove `weighted` from
  EXPLAINER. Acceptance: docs list only sum/mean. Verification: Tier 3. Status: open.
- **[ISS-064] [P3] Web page inventories omit `/chat` (and DEV_GUIDE omits `/lake`).**
  Evidence: `README.md:34-35,294-303`, `docs/DEV_GUIDE.md:75` vs
  `Components/Pages/Chat.razor:1` and `Web/Program.cs:307`. Proposed fix: add `/chat` and
  `/api/chat` to README and `/chat`/`/lake` to DEV_GUIDE. Acceptance: inventories match the
  `@page` directives and API map. Verification: Tier 3. Status: open.
- **[ISS-065] [P3] README workflow contradicts the merge-only/Draft-PR rule.** Evidence:
  `README.md:137,140-141` says "Commit & push" and "any commit on `main`", while
  `AGENTS.md:10-12` and `.kilo/WORKFLOW.md:152-159` forbid committing to `main`. Proposed
  fix: rename to "Commit & Draft PR" and say "any commit on a work branch". Acceptance:
  README matches AGENTS/WORKFLOW. Verification: Tier 3. Status: open.
- **[ISS-066] [P4] Docs polish: `check-db` sample omits `schema_version`, CHANGELOG has two
  `[Unreleased]` sections, and CLI usage omits shipped commands.** Evidence:
  `docs/DEPLOY.md:33` vs `Data/SchemaInitializer.cs:256`; `CHANGELOG.md:6,275`;
  `src/EconData.Cli/Commands/SupportCommands.cs:60-68` omits `backup`, `lake rebuild`, and
  `lake import-from-sqlite` (implemented at `CliCommands.cs:8`, `Core/Cli/LakeCommands.cs:
  12-15`). Proposed fix: update the sample, fold the historical block, and generate usage
  from `CliCommands.All`/`LakeCommands.Order`. Acceptance: docs/output list every shipped
  command and one `[Unreleased]`. Verification: Tier 3. Status: open.

## Phase 2 fix status

- [2026-11-30] [DONE] ISS-021: removed the stray `CL` from CPTPP (Chile is `CHL` and was
  already listed) and added load-time validation in `EntitySeed.Load` so every membership
  aggregate and member must be a declared entity. Membership pairs drop from 96 to 95,
  all resolving. Evidence:
  `EntitySeedTests.EveryMembershipReferenceResolvesAndCPTPPContainsChile`,
  `RejectsUnknownMembershipMember`, `RejectsUnknownAggregateInMemberships`; Tier 1
  mutations (remove validation; re-add `CL`) failed the tests, restored. Commit `eb2deb9`.
- [2026-11-30] [DONE] ISS-022: catalog and seed validation. Metrics reject empty/duplicate
  codes, unknown providers (`Vocabulary.Providers`), missing
  `metric_name`/`provider`/`dataset`/`indicator_code`/`unit`, and unparsable
  `unit_normalization` (pre-parsed at x=1). Entities reject empty/duplicate codes, aliases
  to unknown entities, duplicate `(provider, provider_code)` aliases, empty alias fields,
  and unresolved memberships. Evidence: `MetricsCatalogTests.InvalidCatalogCombinationsAreRejected`
  (incl. empty code, unknown provider, missing fields, `x/0`),
  `DuplicateMetricCodesAreRejected`, and `EntitySeedTests.RejectsEmptyEntityCode`,
  `RejectsDuplicateEntityCodes`, `RejectsAliasToUnknownEntity`, `RejectsDuplicateAliases`,
  `RejectsAliasWithEmptyProvider`/`ProviderCode`. Tier 1 mutations (revert either file)
  failed the new tests, restored. Commit `6832339` (stacked on ISS-021).
- [2026-11-30] [DECISION] ISS-023 (was `needs-decision`): the supported aggregation
  vocabulary is `none`/`sum`/`mean` (the aggregator only implements sum/mean; `weighted`
  was only in docs). Validate it at load and align the DuckDB derived-table `CHECK` with
  SQLite.
- [2026-11-30] [DONE] ISS-023: `Vocabulary.Aggregations` + `MetricsCatalog.Validate`
  rejects an unknown aggregation with the allowed set; DuckDB
  `dbe_derived_observations.aggregation_method` now has the same `IN ('sum','mean')`
  CHECK as SQLite; EXPLAINER aggregation values corrected. Evidence:
  `MetricsCatalogTests.InvalidCatalogCombinationsAreRejected` (`"summ"`); Tier 1 mutation
  (revert `MetricsCatalog.cs`) failed the test, restored; Tier 2 scratch
  `lake init`/`lake status` succeeded and `check-db` reported `schema_version=2`, 16
  tables, `integrity_check=ok`. Commit `5b52899` (stacked on ISS-022).
- [2026-11-30] [DECISION] ISS-024 (was `needs-decision`): consume
  `pipeline_settings.default_start_year`/`default_end_year` as metric-year fallbacks and
  `RAG_RECENT_POINTS` in CLI/Web vectorization; remove the genuinely unused
  `include_forecasts` and `db_batch_size` keys.
- [2026-11-30] [DONE] ISS-024: `DataTransformer` falls back to the pipeline-settings year
  bounds; CLI `vectorize` and Web `PipelineJobExecutor` use `config.RagRecentPoints`;
  `include_forecasts`/`db_batch_size` removed from `PipelineSettings`, `metrics.json`, and
  the catalog test. Evidence: `DataTransformerTests.FallsBackToPipelineSettingsWhenMetricYearsAreAbsent`,
  `PipelineJobExecutorTests.RecentPoints_ComeFromConfig`; Tier 1 mutations (revert
  `DataTransformer.cs`; hardcode `Vectorizer.DefaultRecentPoints`) failed the tests,
  restored. Commit `da538a4` (stacked on ISS-023).
- [2026-11-30] [DECISION] ISS-025 (was `needs-decision`): install a `CancellationTokenSource`
  in `Program.Main` on `CancelKeyPress`, thread its token through `extract`, `vectorize`,
  `chat`, and `lake`, and return exit code 130. Atomic bronze/silver writes (ISS-001) and
  the rebuild `finally` cover the no-partial-state requirement.
- [2026-11-30] [DONE] ISS-025: Ctrl+C now cancels gracefully instead of hard-killing.
  Evidence: `CliProgramTests.CancelledExtract_Returns130AndLeavesNoSilverPartition` (blocking
  source, cancel mid-extract, exit 130, no `.parquet`/`.tmp-*` in silver); Tier 1 mutation
  (return 0 instead of 130) failed the test, restored. Commit `c6a360e` (stacked on
  ISS-024).
- [2026-11-30] [DECISION] ISS-026 (was `needs-decision`): reject the flag with exit code 2
  on commands that do not implement preview; keep it on `lake import-from-sqlite`.
- [2026-11-30] [DONE] ISS-026: `extract --dry-run` now exits 2 before loading the catalog or
  touching SQLite/lake. Evidence:
  `CliProgramTests.ExtractDryRun_IsRejectedWithoutSideEffects` (exit 2, no DB, no
  parquet); Tier 1 mutation (remove the guard) failed the test, restored. Commit
  `04ec66c` (stacked on ISS-025).
- [2026-11-30] [DONE] ISS-001: bronze/silver Parquet writes go to a sibling temp file and
  atomically move into place (silver `.count` sidecar after the move); an injected mid-write
  failure leaves the prior partition byte-identical. Evidence:
  `LakeTierTests.Silver_InjectedWriteFailureLeavesPriorPartitionReadable`,
  `Bronze_InjectedWriteFailureLeavesPriorRunReadable`; Tier 1 mutation (write directly to the
  final path) failed the test, restored. Commit `cd56a9a`.
- [2026-11-30] [DONE] ISS-005: `lake status` skips an unreadable bronze/silver partition,
  logs a warning naming the metric, and stays successful. Evidence:
  `LakeTierTests.Silver_CorruptPartitionIsSkippedAndStatusStaysSuccessful`,
  `Bronze_CorruptPartitionIsSkippedAndStatusStaysSuccessful`. Commit `cd56a9a`.
- [2026-11-30] [DONE] ISS-002: `GoldTier.RebuildFromSilverAsync` reads `COUNT(*)` per
  metric from the staged DuckDB file instead of trusting the attempted upsert count, so a
  gold-side dedupe/drop fails validation and the live gold is not swapped. Evidence:
  `LakeTierTests.GoldRebuilder_DetectsGoldSideDedupeAndDoesNotSwap`; Tier 1 mutation
  (off-by-one in the count gate) failed the test, restored. Commit `62f48e6`.
- [2026-11-30] [DONE] ISS-014: `ImportFromSqlite` compares per-table SHA-256 value
  checksums for observations (`val`/`raw_val`) and derived rows
  (`val`/`member_count`/`covered_count`) in addition to natural keys; a payload mismatch
  sets `IsMatch = false` and leaves live gold untouched. Evidence:
  `ImportFromSqliteTests.CorruptedGoldValues_ReportChecksumMismatch`,
  `ValueChecksum_CanonicalizesNullsAndNumbers`; Tier 1 mutation (skip checksum compare)
  failed the test, restored. Commit `62f48e6`.
- [2026-11-30] [DONE] ISS-011: `GetSeriesForEntities` now passes `withSourceKind: true`, so
  aggregate-entity series report `source_kind = "derived"` like `GetSeries`. Evidence:
  `AnalyticsServiceTests.GetSeriesForEntities_LabelsDerivedAggregateRows`; Tier 1 mutation
  (revert the flag) failed the test, restored. Commit `5aa9720`.
- [2026-11-30] [DONE] ISS-013: series and ranking order append deterministic tie-breakers
  (`entity_code`, `source_kind`, `end_date`, `id`), so equal-value and same-date
  raw/derived rows match across engines. Evidence:
  `AnalyticsServiceTests.GetSeries_BreaksSameDateTiesBySourceKind`,
  `RankEntities_BreaksValueTiesByEntityCode`, `GetRanking_BreaksValueTiesByEntityCode`;
  Tier 1 mutation (drop the ranking tie-breaker) failed the test, restored. Commit
  `5aa9720`.
- [2026-11-30] [DONE] ISS-012: `ReadThroughCache` tags in-flight loads with the current
  generation; `Invalidate` bumps the generation and clears both the cache and the
  in-flight map, so a caller starting after invalidation starts a fresh load. A stale
  load still completes for its existing waiters but cannot cache or evict the newer
  in-flight entry. Evidence:
  `ReadThroughCacheTests.CallerAfterInvalidate_StartsFreshLoadAndSurvivesStaleCompletion`;
  Tier 1 mutation (revert the file) failed the test, restored. Commit `50d0fe1`.
- [2026-11-30] [DONE] ISS-015: `DataTransformer` rejects `Infinity`/`-Infinity`/`NaN`
  tokens and any value that becomes non-finite during unit normalization, counting each
  as skipped so no infinite `val` reaches `ObservationRecord`. Evidence:
  `DataTransformerTests.SkipsInfiniteAndOverflowingValues`,
  `SkipsValuesThatOverflowDuringNormalization`; Tier 1 mutation (revert the file) failed
  both tests, restored. Commit `e228380`.
- [2026-11-30] [DECISION] ISS-016 (was `needs-decision`): adopt the tracker's proposed
  policy. Retry only 408/429/5xx, network/timeout errors, and malformed JSON; other 4xx
  throw `HttpStatusException` (derives from `HttpRequestException`, carries `StatusCode`
  and `RetryAfter`) after one call; `Retry-After` delta/date overrides backoff; DBnomics
  routes through the shared `HttpJsonFetcher`. No schema change; the new exception type is
  additive and existing `HttpRequestException` handling still covers it.
- [2026-11-30] [DONE] ISS-016: transient-only retry, typed permanent status, `Retry-After`,
  and a single fetcher shared by DBnomics/FRED/EIA. Evidence:
  `HttpJsonFetcherTests.PermanentClientError_IsNotRetried`,
  `TransientServerError_RetriesThreeTimesThenThrowsStatus`, `RequestTimeout_IsRetried`,
  `TooManyRequests_HonorsRetryAfterDelta`, `TooManyRequests_HonorsRetryAfterDate`,
  `ServerErrorWithoutRetryAfter_UsesBackoff`, `MalformedJson_IsRetried`,
  `DBnomicsExtractorTests.PermanentClientError_IsNotRetried`. Tier 1 mutations
  (treat 4xx as transient; ignore `Retry-After`) failed the tests, restored. Commit
  `655787d`.
- [2026-11-30] [DONE] ISS-017: caller cancellation is re-thrown before the retry catch, so
  a cancelled request does not retry or log. Evidence:
  `HttpJsonFetcherTests.CallerCancellation_IsNotRetried` (one handler call,
  `OperationCanceledException`). Commit `655787d`.
- [2026-11-30] [DECISION] ISS-034 (was `needs-decision`): quarantine an invalid layout to
  `.corrupt-<utc>.bak`, return the default with a warning, and suppress Builder autosave
  and Save until the warning is acknowledged.
- [2026-11-30] [DONE] ISS-034: `DashboardLayoutStore.LoadWithStatus()` reports recovery;
  the Builder shows the warning plus an Acknowledge button and never autosaves while
  suppressed. Evidence:
  `DashboardLayoutStoreTests.Load_CorruptLayout_QuarantinesAndWarns`; Tier 1 mutation
  (delete instead of backup) failed the test, restored. Commit `d7fb6e8`.
- [2026-11-30] [DECISION] ISS-035 (was `needs-decision`): allow an empty widget list; the
  default is only for a missing file.
- [2026-11-30] [DONE] ISS-035: zero widgets validates and round-trips; the empty-state page
  autosaves the removal. Evidence:
  `DashboardLayoutStoreTests.Save_EmptyLayout_RoundTrips`; Tier 1 mutation (re-add the
  zero-widget rejection) failed the test, restored. `verify-ui.sh` -> 3 passed. Commit
  `d7fb6e8`.
- [2026-11-30] [DECISION] ISS-008 (was `needs-decision`): remove the three vocabulary CHECKs
  from fresh DDL so fresh and migrated databases both rely on `Configuration/Vocabulary.cs`.
- [2026-11-30] [DONE] ISS-008: `sql/sqlite/schema.sql` no longer CHECKs
  `entity_type`/`category`/`frequency` (the aggregation CHECK remains). Evidence:
  `SchemaInitializerTests.FreshSchema_DoesNotEnforceVocabularyChecks`; Tier 1 mutation
  (re-add the entity_type CHECK) failed the insert, restored. Commit `a8f0873`.
- [2026-11-30] [DONE] ISS-009: `SchemaInitializer.Verify` now requires `schema_version=2`
  and the full expected 11-table/3-view set, and reports missing names. Evidence:
  `Verify_FailsOnOldSchemaVersion`, `Verify_FailsOnMissingView`; Tier 1 mutation (revert
  `Verify`) failed both, restored; Tier 2 scratch `check-db` -> exit 1 for version 1,
  exit 0 for a fresh schema. Commit `a8f0873`.
- [2026-11-30] [DONE] ISS-010: `SchemaParityTests` now compares a structural fingerprint
  (tables/views/columns/defaults/FKs/indexes) between a fresh DB and a v1→v2 migrated DB,
  and asserts the `aggregation_method` CHECK exists on both SQLite and DuckDB. Evidence:
  `FreshSchemaMatchesMigratedSchema`, `AggregationConstraintExistsOnBothEngines`; Tier 1
  mutation (drop the DuckDB CHECK) failed the parity test, restored. Commit `282a7c6`.
- [2026-11-30] [DONE] ISS-004: derived aggregation now runs one guarded call per metric in
  both SQLite and gold paths; a failure records only `aggregate:<code>` and healthy metrics
  still write derived rows. Evidence:
  `PipelineRunnerTests.AggregationFailure_IsIsolatedPerMetric` (population derived rows
  exist while gdp_usd fails); Tier 1 mutation (revert to all-in-one catch) failed, restored.
  Commit `f2a62ba`.
- [2026-11-30] [DONE] ISS-028: `InMemoryLogSink.EndJob` clears the job tag in the job
  `finally` (leaving a newer job's tag intact), so post-job lines are untagged. Evidence:
  `JobServiceTests.PostJobLogs_AreNotTaggedWithTheFinishedJob`,
  `InMemoryLogSinkTests.EndJob_ClearsTagButNotANewerJob`; Tier 1 mutation (remove `EndJob`)
  failed, restored. Commit `21a1756`.
- [2026-11-30] [DECISION] ISS-029 (was `needs-decision`): dispose each terminal CTS and
  cancel+await the running task from `ApplicationStopping`.
- [2026-11-30] [DONE] ISS-029: `JobService` owns `IAsyncDisposable`/`StopAsync`, clears and
  disposes the per-job CTS in `finally`, and Program registers `StopAsync` on
  `ApplicationStopping`. Evidence:
  `JobServiceTests.StopAsync_CancelsAndAwaitsBlockingJob`; Tier 1 mutation (no-op
  `StopAsync`) failed, restored. Commit `21a1756`.
- [2026-11-30] [DECISION] ISS-030 (was `needs-decision`): neutralize formula-leading text
  and quote CR/LF; keep numeric values unmodified.
- [2026-11-30] [DONE] ISS-030: `CsvExport.Field` quotes `, " CR LF` and prefixes
  `= + - @` text with `'` (numeric values opt out). Evidence:
  `CsvExportTests.WriteAsync_QuotesNewlinesAndNeutralizesFormulas`; Tier 1 mutation (drop
  CR/LF from special chars) failed, restored. Commit `b976f3d`.
- [2026-11-30] [DECISION] ISS-031 (was `needs-decision`): point the 202 `Location` at
  `/api/jobs/current` rather than adding a new endpoint.
- [2026-11-30] [DONE] ISS-031: `POST /api/jobs` Location resolves. Evidence:
  `JobApiTests.AcceptedLocation_ResolvesToCurrentJob`; Tier 1 mutation (old
  `/api/jobs/{id}`) returned 404 and failed the test. Commit `941d2e1`.
- [2026-11-30] [DONE] ISS-032: read/export endpoints pass `HttpContext.RequestAborted`
  into `WebReadModel`, and `CsvExport.WriteAsync` checks it per row. Evidence:
  `CsvExportTests.WriteAsync_PreCancelledToken_Throws`; Tier 1 mutation (remove the checks)
  failed, restored. Commit `941d2e1`.
- [2026-11-30] [DONE] ISS-033: `ApiJsonContext` adds `List<CorrelationResult>` and
  `LogEntry[]`. Evidence: `ApiJsonContextTests.SourceGenCoversCorrelationListAndLogArray`.
  Commit `941d2e1`.
- [2026-11-30] [DECISION] ISS-042 (was `needs-decision`): add a configurable cosine
  similarity floor (`RAG_MIN_SIMILARITY`, default `0.0` to preserve current behavior) and
  filter retrieved docs before building the prompt.
- [2026-11-30] [DONE] ISS-042: `RagAnswerer` filters hits below `MinSimilarity`; a
  below-threshold query returns `NoContextAnswer` with zero LLM calls. Evidence:
  `RagAnswererTests.Answer_BelowThreshold_ReturnsNoContextWithoutCallingLlm`; Tier 1
  mutation (force floor 0) failed, restored. Commit `295eeba`.
- [2026-11-30] [DECISION] ISS-043 (was `needs-decision`): persist each successful embedding
  batch immediately and report the persisted count on failure; orphan cleanup stays
  skipped when the build is incomplete.
- [2026-11-30] [DONE] ISS-043: `Vectorizer` upserts per batch; a second-batch failure keeps
  the first batch and a retry embeds only the remainder. Evidence:
  `VectorizerIntegrationTests.VectorizeFailureOnSecondBatch_PersistsFirstBatch`; Tier 1
  mutation (revert to all-at-end upsert) failed, restored. Commit `007a46e`.
- [2026-11-30] [DONE] ISS-044: intent classification rethrows caller cancellation and
  `LLMException` connectivity failures; tool dispatch rethrows cancellation and checks the
  token inside its try. Evidence:
  `ChatOrchestratorTests.ClassificationConnectivityFailure_Propagates`,
  `ClassificationCancellation_Propagates`, `ToolDispatchCancellation_Propagates`; Tier 1
  mutations (drop the LLM rethrow; drop the dispatch token check) failed, restored. Commit
  `33d39a9`.
- [2026-11-30] [DONE] ISS-045: Ollama/LLM clients rethrow caller cancellation before the
  retry catch, so no further HTTP calls are made. Evidence:
  `OllamaEmbedderTests.CallerCancellation_IsNotRetried`,
  `LLMClientTests.CallerCancellation_IsNotRetried`; Tier 1 mutation (drop the embedder
  cancellation catch) failed, restored. Commit `d62505c`.
- [2026-11-30] [DONE] ISS-046: dimension mismatch throws
  `EmbeddingDimensionException` (non-retryable) naming the model, actual/expected sizes,
  and `vectorize --reembed`. Evidence:
  `OllamaEmbedderTests.WrongDimensionFailsOnceWithActionableMessage`; Tier 1 mutation
  (drop the non-retry catch) failed, restored. Commit `d62505c`.
- [2026-11-30] [DECISION] ISS-047 (was `needs-decision`): send a configurable `max_tokens`
  (default 1024, `0` omits) and cap retrieved context with `RAG_CONTEXT_MAX_CHARS`
  (default 12000).
- [2026-11-30] [DONE] ISS-047: `LLMClient` sends `max_tokens`; `RagAnswerer` truncates
  context to the budget. Evidence:
  `LLMClientTests.ChatPostsExpectedPayloadToChatCompletions`, `BuildPayload_OmitsMaxTokensWhenZero`,
  `RagAnswererTests.BuildMessages_TruncatesOversizedContext`; Tier 1 mutations (drop
  truncation; drop `max_tokens`) failed, restored. Commit `007bb59`.
- [2026-11-30] [DONE] ISS-048: `VectorStore.OpenWithExtension` wraps load failures in
  `VectorStoreException` naming the resolved path and `ECONDATA_SQLITE_VEC_PATH`; init
  paths catch it and continue with a warning. Evidence:
  `VectorStoreTests.MissingExtension_ThrowsActionableVectorStoreException`; Tier 1
  mutation (remove wrapper) failed, restored. Commit `7c4e261`.
- [2026-11-30] [DONE] ISS-049: `Upsert`/`Search` reject non-768 vectors before SQL. Evidence:
  `VectorStoreTests.Upsert_RejectsWrongDimensionBeforeTouchingSqlite`,
  `Search_RejectsWrongDimension`; Tier 1 mutation (drop the guard) failed, restored. Commit
  `7c4e261`.
- [2026-11-30] [DECISION] ISS-050 (was `needs-decision`): a missing required view is a
  blocker (init-db); an unrecognized view shape stays a warning.
- [2026-11-30] [DONE] ISS-050: strict `SchemaInitializer.Verify` makes a dropped snapshot
  view a blocker; `doctor` exits nonzero. Evidence:
  `DiagnosticsServiceTests.DroppedSnapshotView_IsBlocker`,
  `CliProgramTests.Doctor_WithDroppedSnapshotView_ReturnsNonZero`; Tier 1 mutation (drop the
  required view) failed, restored. Commit `d375ba1`.
- [2026-11-30] [DONE] ISS-051: HTTP middleware logs any status >= 400 even on
  `/api/jobs`/static paths. Evidence:
  `HttpLogFilterTests.ErrorStatus_IsLoggedEvenOnNoisyPaths`,
  `HttpErrorLoggingTests.ErrorOnFilteredPath_IsLogged`; Tier 1 mutation (ignore status)
  failed, restored. Commit `d375ba1`.
- [2026-11-30] [DONE] ISS-052: `DiagnosticsService` accepts an explicit root (CLI passes
  `root`) and uses it for config/schema/vec/lake instead of CWD. Evidence:
  `DiagnosticsServiceTests.LakeCheckUsesExplicitRoot`; Tier 1 mutation (ignore root)
  failed, restored. Commit `55a9182`.
- [2026-11-30] [DONE] ISS-054: `InMemoryLogSink` appends `Exception` detail to the message
  so failed pipeline steps show the reason. Evidence:
  `InMemoryLogSinkTests.ErrorWithException_IncludesExceptionDetail`; Tier 1 mutation (drop
  the append) failed, restored. Commit `55a9182`.
- [2026-11-30] [DECISION] ISS-055 (was `needs-decision`): resolve catalogs during Web
  startup and warn (not reject) on an unknown `LOG_LEVEL`.
- [2026-11-30] [DONE] ISS-055: Web resolves `MetricsCatalog`/`EntitySeed` before serving;
  `LoggingSetup` warns on an unknown level and uses INFO. Evidence:
  `LoggingSetupTests.UnknownLogLevel_WarnsAndDefaultsToInfo`; Tier 1 mutation (force
  `unknown=false`) failed, restored. Commit `de0f5bd`.
- [2026-11-30] [DONE] ISS-057: doctor probe timeout is injectable; its test now runs in
  ~50 ms and fails if the timeout is ignored. Evidence:
  `DiagnosticsServiceTests.ProbeTimeoutIsBounded`; Tier 1 mutation (force 3 s) failed,
  restored. Commit `ae35f67`.
- [2026-11-30] [DONE] ISS-058: `WebAppFixture` tracks its temp gold directory and deletes it
  on disposal. Evidence: `ApiEndpointsTests` run leaves no `/tmp/econdata-web-gold-*`
  (`find -mmin -2`). Commit `d71e5e9`.
- [2026-11-30] [DONE] ISS-059: every CI job has `timeout-minutes` (build 30, ledger 5, UI
  30, perf 20). Evidence: `.github/workflows/ci.yml`. Commit `d71e5e9`.
- [2026-11-30] [DONE] ISS-060: Playwright cache key hashes the csproj; perf selects an
  ephemeral free port (occupied `--port` exits early); `verify.sh --uat` traps EXIT cleanup.
  Evidence: syntax checks, occupied-port run, `--iterations 1` smoke run. Commit `d71e5e9`.

- [2026-11-30] [DECISION] ISS-007 (was `needs-decision`): register entities and write
  observations in one transaction; sweep stage files older than one hour at rebuild/import.
- [2026-11-30] [DONE] ISS-007: `DatabaseLoader.UpsertObservations` uses one connection
  transaction for registration + observations; `LakePaths.SweepStaleStageFiles` runs before
  gold rebuild/import. Evidence:
  `DatabaseLoaderIntegrationTests.FailedObservationWrite_RollsBackAutoRegisteredEntity`,
  `LakeTierTests.SweepsStaleGoldStageFiles`, stale-file assertion in
  `GoldRebuilder_RemovesStaleRowsAndSwapsAtomically`; Tier 1 mutations (drop the shared
  transaction; remove the age cutoff) failed the tests, restored. Commit `b8d6639`.

- [2026-11-30] [DECISION] ISS-041 (was `needs-decision`): persist a monotonic `revision`,
  compare-and-swap under the store gate, and show a conflict alert with reload/overwrite.
- [2026-11-30] [DONE] ISS-041: `DashboardLayoutStore.TrySaveAsync` returns a conflict for a
  stale revision and leaves the file untouched; Builder pauses autosave and offers Reload
  latest or Overwrite this tab. Evidence:
  `DashboardLayoutStoreTests.TrySave_StaleRevision_ConflictsAndLeavesFileUnchanged`;
  Playwright UI suite 3/3. Commit `4ed56e0`.

- [2026-11-30] [DONE] ISS-061: README/EXPLAINER now define `auto` as ready gold (schema +
  at least one observation), matching `IsReady`/`UsesGold`. Tier 3: code/readiness tests.
  Commit `5566c96`.
- [2026-11-30] [DONE] ISS-062: DEPLOY scale text now references the 46-metric catalog and
  provider-dependent observation counts instead of stale 9/75k/1,892 figures. Commit
  `5566c96`.
- [2026-11-30] [DONE] ISS-063: already fixed by ISS-023; EXPLAINER lists only
  `none`/`sum`/`mean` (verified by grep). Commit `5566c96`.
- [2026-11-30] [DONE] ISS-064: README/DEV_GUIDE inventories now include `/chat`, `/lake`,
  `/api/chat` and match the `@page` directives. Commit `5566c96`.
- [2026-11-30] [DONE] ISS-065: README workflow is "Commit & Draft PR" and "any commit on a
  work branch", matching AGENTS/WORKFLOW. Commit `5566c96`.
- [2026-11-30] [DONE] ISS-066: `check-db` sample shows `schema_version=2; missing=none`;
  one `[Unreleased]` section; CLI usage is generated from `CliCommands.All` +
  `LakeCommands.Order` with a test covering every command/subcommand. Commit `5566c96`.

- [2026-11-30] [DONE] ISS-036: Runner uses a disposal CTS, tokenised `WaitAsync`, checks
  `_disposed` before `StateHasChanged`, and cancels refresh work in `Dispose` instead of
  disposing the gate. Evidence: new Playwright
  `Runner_NavigatingAwayMidRun_HasNoDisposedErrors` (passes) and full UI suite. Commit
  `0be3832`.

- [2026-11-30] [DONE] ISS-037: Builder re-checks `_disposed` after the module import and
  disposes a late module; import failures re-render a warning with a **Retry dashboard
  scripts** action that re-imports and re-initializes. Evidence: existing Playwright Builder
  chart suite 4/4; a route-abort probe of the dynamic import was unreliable and removed.
  Commit `148163f`.

- [2026-11-30] [DONE] ISS-038: Overview tracks lake/freshness errors separately and renders
  an error banner with Retry instead of the loading/empty placeholders. Evidence: code
  paths + UI build; forced-failure browser automation not added. Commit `a96566d`.
- [2026-11-30] [DONE] ISS-039: shared `ErrorBanner` (role=alert + Retry) is used by Metrics,
  Runs, and Lake loaders. Commit `a96566d`.
- [2026-11-30] [DONE] ISS-040: search/chat/data/builder fields have labels or ARIA names,
  the nav has an aria-label, and Runner progress exposes aria-valuemin/max/now. Evidence:
  Playwright `KeyControls_HaveAccessibleNames` (5/5 UI tests). Commit `a96566d`.

- [2026-11-30] [DECISION] ISS-018 (was `needs-decision`): warn and count the discrepancy,
  then use the aligned prefix.
- [2026-11-30] [DONE] ISS-018: `DataTransformer` logs "N periods but M values", adds the
  discrepancy to `skipped`, and keeps the first `min` rows. Evidence:
  `DataTransformerTests.WarnsWhenPeriodAndValueCountsDiffer`; Tier 1 mutation (remove the
  warning) failed, restored. Commit `9c7b344`.
- [2026-11-30] [DECISION] ISS-019 (was `needs-decision`): reuse the existing canonical code
  and name, only recording the alias.
- [2026-11-30] [DONE] ISS-019: `RegisterUnknown` returns the canonical code without
  overwriting `_entityNames`. Evidence:
  `EntityResolverTests.RegisterUnknown_ExistingCanonicalKeepsCuratedName`; Tier 1 mutation
  (disable the guard) failed, restored. Commit `9c7b344`.
- [2026-11-30] [DECISION] ISS-020 (was `needs-decision`): treat `no such table` as an absent
  registry (gold-only runs), but propagate other `SqliteException`s.
- [2026-11-30] [DONE] ISS-020: alias lookup no longer swallows transient DB failures; a
  corrupt/unreadable registry throws and does not register the code. Evidence:
  `EntityResolverTests.AliasQueryFailure_PropagatesAndDoesNotRegister`; gold-only analytics
  tests also pass. Commit `9c7b344`.

- [2026-11-30] [DECISION] ISS-027 (was `needs-decision`): per-command flag allowlists,
  required values, duplicate rejection, and reject a bare `--` with exit 2.
- [2026-11-30] [DONE] ISS-027: `Arguments` records repeats/separator; `ValidateOptions`
  enforces allowlists/values/required flags before dispatch. Evidence:
  `CliProgramTests.InvalidOptions_ExitTwoWithoutWrites` (unknown flag, duplicate, `--`),
  existing missing-metrics test; Tier 1 mutation (skip allowlist) failed, restored. Commit
  `1bf3162`.

- [2026-11-30] [DECISION] ISS-053 (was `needs-decision`): add a read-only observation
  parity check to `doctor` when both stores have data, warning with the repair command.
- [2026-11-30] [DONE] ISS-053: `AddLakeCheck` compares natural keys + value checksums for
  observations and warns when gold drifts from SQLite. Evidence:
  `DiagnosticsServiceTests.WarnsWhenGoldObservationDriftsFromSqlite`; Tier 1 mutation
  (skip mismatch branch) failed, restored. Commit `df97550`.

- [2026-11-30] [DECISION] ISS-056 (was `needs-decision`): cap the dated log at 50 MB with
  five archives and discard async overflow beyond 10,000 queued entries.
- [2026-11-30] [DONE] ISS-056: `LoggingSetup` bounds the dated `FileTarget` and the
  `AsyncTargetWrapper`. Evidence: `LoggingSetupTests.DatedLogAndAsyncQueue_AreBounded`;
  Tier 1 mutation (drop the archive limit) failed, restored. Commit `e549bdb`.

- [2026-11-30] [DECISION] ISS-006 (was `needs-decision`): add
  `PipelineOutcome.PartiallySucceeded` for a gold failure after SQLite committed, carrying
  the SQLite row count and gold error; run status becomes `PARTIAL`.
- [2026-11-30] [DONE] ISS-006: gold upsert is isolated in its own catch; partial outcomes
  count as failures for status/failed-metric reporting without losing committed SQLite
  rows. Evidence: `PipelineRunnerTests.PartialOutcome_ReportsCommittedRowsAndPartialStatus`;
  Tier 1 mutation (partial not treated as failed) failed, restored. Commit `914fd17`.

- [2026-11-30] [DECISION] ISS-003 (was `needs-decision`): reconcile aliases, memberships, and
  metric synonyms with config; keep entities/metrics/sources append-only to avoid deleting
  observation parents.
- [2026-11-30] [DONE] ISS-003: `SeedEntities`/`SeedMemberships`/`UpsertMetrics` upsert and
  delete absent aliases/memberships/synonyms in one transaction. Evidence:
  `DatabaseLoaderIntegrationTests.ReconcilesAliasesMembershipsAndSynonymsWithConfig`;
  Tier 1 mutation (skip alias reconcile) failed, restored. Commit `46064ed`.

## Chat tool-call output (2026-12-01)

- [2026-12-01] [DONE] CLI chat drift: `chat` now uses `ChatOrchestrator`
  (`IChatAssistant`) instead of the RAG-only answerer, matching README/DEV_GUIDE.
  Evidence: `CliProgramTests.Chat_WithInjectedModels_AnswersOneShotQuestion`,
  `Chat_WithShowTools_PrintsTheToolCallUsed`; `ChatReplTests` cover history/sources/tools.
- [2026-12-01] [DONE] Objective answers expose `ToolCalls` with arguments, status, rows,
  and error on `/api/chat`, `/chat`, and the CLI. Evidence:
  `ChatOrchestratorTests` (ok/invalid/failed/no-data/multi-call),
  `ChatToolCallTests`, `ChatToolCallPresentationTests`,
  `ChatEndpointSuccessTests.Ask_ObjectiveQuestion_ReturnsTheToolCallsUsed`,
  `ChatAnswerServiceTests.ObjectiveAnswerMapsToolCallsToTheWireDto`.
- [2026-12-01] [FIXED] `tests/Shared/StubChatModel` overload shadowing: a single reply was
  interpreted as the model name, so queued replies were ignored. Evidence:
  `ChatOrchestratorTests.StubModelRawIntentReply_IsObjective`.
- [2026-12-01] [DONE] Final gates: build 0 warnings; full suite 469 Core + 207 Web
  (1 live eval skipped); coverage 100% lines/branches; format clean; Playwright 6/6;
  mutations proven. Commit `93196e5`; Draft PR
  https://github.com/muhammadbadar1998/ECONDATA/pull/31. CI: all required checks pass.

## Coverage exclusion hardening (2026-12-01)

- [2026-12-01] [DONE] Line-number coverage exclusions removed. `coverage.py` rejects
  `path:line`; `CoveragePolicyTests` check no line ranges, existing literal paths, and
  justified attributes. Evidence: `CoveragePolicyTests` (green), temp line exclusion ->
  `coverage.py` exit 2.
- [2026-12-01] [FIXED] Stale exclusion paths removed:
  `Core/Analytics/AnalyticsDtos.cs`, `Core/Analytics/ChatResponse.cs`,
  `Web/Services/ChatDtos.cs`.
- [2026-12-01] [DONE] Defensive branches covered by tests/seams:
  `DiagnosticsService.verifySchema`, `PipelineJobExecutor.verifySchema`,
  `DashboardLayoutStore.moveFile`, `CliCommands.Descriptions`; SIGINT handler is the single
  justified `[ExcludeFromCodeCoverage]`.
- [2026-12-01] [DONE] `ChatToolCallDto.FromRecord` moved to `ChatToolCallMapper` so the
  excluded DTO file is logic-free; mapper covered by `ChatToolCallTests`.
- [2026-12-01] [DONE] Duplicated defaults centralized (`AppConfig`, `RagAnswerer`,
  `Vectorizer`, `AnalyticsLimits`, `ChatLimits`, SQLite busy timeout); parity test added.
  Evidence: full `verify.sh --enforce-coverage` -> 476 Core + 209 Web, 100% lines/branches,
  format clean; mutation of `OllamaTimeout` default failed the parity test.
- [2026-12-01] [DONE] Commit `28c8da3`; Draft PR
  https://github.com/muhammadbadar1998/ECONDATA/pull/32. CI: build & test (coverage),
  verification ledger, browser tests, perf report, GitGuardian all pass.
