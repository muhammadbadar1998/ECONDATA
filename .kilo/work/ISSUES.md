# Issues

## Open

None.

## Resolved

- **UI behavior now browser-tested.** `tests/EconData.Web.Playwright` +
  `scripts/verify-ui.sh` automate bounded-DOM virtualization, push-driven Runner updates,
  and lazy/incremental Builder charts. The tests are opt-in (`ECONDATA_UI_TESTS=1`);
  `dotnet test EconData.slnx` skips them so browser-less CI stays green.
- **DuckDB read-only pool.** `GoldConnectionPool` reuses read-only connections and is
  recreated whenever `GoldFileStamp` (file length/write time + WAL) changes, so a
  `lake rebuild` swap cannot serve a connection to the old inode.
- **UI latency budgets (P1).** Query rewrites + cached read model: coverage 129→1.4 ms,
  entities 47→1.5 ms, snapshot 2→1.2 ms p95 `measure.sh --label p1-final`; all under
  the plan budgets.

## Accepted gaps

- **ECharts modular build (plan 15).** Deferred: the plan explicitly excludes a JS build
  toolchain; the vendored full bundle is lazy-loaded on Builder only.
- **Chat token streaming (plan 14).** Deferred: needs an SSE LLM contract and a running
  Ollama in CI; the chat remains request/response (plan marks this optional and last).
- **Bootstrap ordering.** `extract --gold`/`lake init` create the gold schema; `doctor` is
  read-only and reports readiness. This is documented rather than changed.

## Resolved

- **Chat failed on "Canadian GDP" when Ollama was not running.** The log showed
  `EmbeddingException: Connection refused (127.0.0.1:11434)`, the endpoint returned an
  unhandled 500 `text/plain`, and the page then threw `JsonException: 'E' is an invalid
  start of a value`. `/api/chat` now returns 503 JSON for both LLM and embedding
  failures, and the page parses failures defensively. Covered by
  `ChatBackendFailureTests` (mutation-checked).

- **Data page failed with "The SSL connection could not be established".** Server-side
  pages call the app's own API over `NavigationManager.BaseUri`; over HTTPS with an
  untrusted dev cert (or a proxy) that self-call failed TLS. The internal client now
  bypasses the proxy and accepts the certificate for loopback only; remote hosts keep
  normal validation. Covered by `LoopbackPolicyTests` and
  `LoopbackHttpClientTests` (real self-signed Kestrel endpoint + HTTPS `/data` render).

- **Gold never pruned.** `lake build-gold`/`lake rebuild` are staged full reconciles:
  removed metrics/rows disappear, per-metric counts are validated against silver, and a
  failed build never replaces live gold. Covered by `LakeTierTests`
  (`GoldRebuilder_*`, `RebuildFromSilver_SkipsUnknownPartitions`).
- **Silver `RowCountsAsync` rescanned partitions.** Per-partition `.count` sidecars are
  now read correctly (the writer/reader key mismatch was fixed) and are invalidated when
  stale/corrupt. Covered by `Silver_RowCountsUsesSidecarAndFallsBackToScan`.
- **Doctor trusted any gold file and any LLM status.** It now uses `GoldTier.IsReady`,
  fails 401/403/404 probes, and warns for schema-only/empty gold. Covered by
  `DiagnosticsServiceTests` and `LLMClientTests`.
- **No host-level startup coverage.** Added a `WebApplicationFactory` test that overrides
  `ECONDATA_SERVING_STORE=gold` via `UseSetting` and asserts startup fails with the
  actionable message. Covered by `StartupValidationTests.StrictGold_WithoutGoldFile_FailsHostStartup`.
- **Coverage contract unmet.** Now 100% line / 100% branch for Core, CLI, and Web, enforced
  by CI (`scripts/verify.sh --enforce-coverage`). Only documented defensive branches are
  line-excluded.
- **Custom `--schema` looked in `/duckdb`.** Shared `DuckDbSchema.Resolve` handles repo,
  nested, and custom layouts; covered by `SchemaPathResolutionTests`.
- **DBnomics paging truncated when `num_found` was absent.** Paging now advances by page
  length; covered by `DBnomicsExtractorTests` (paging, retry, malformed payload).
- **DuckDB positional rewrite was substring-based.** Token-aware rewrite ignores literals,
  comments, casts, and prefix collisions; covered by `AnalyticsConnectionTests`.

- **UI pages faulted or hung on failed fetches.** Data/Entities/Metrics/Runs/Lake now defer
  initial loads and render an inline warning instead of an unhandled exception; the Data
  page treats placeholder selections as unselected. Covered by page/route smoke tests.
- **Builder edit wiped growth configuration.** Editing a growth widget nulled its entity
  and metric. Extracted `DashboardWidgetFactory.ApplyEdit`, which preserves fields the
  editor does not show; covered by factory tests.
- **Dashboard JS interop could fault the circuit.** .NET 11 `BL0016` forced guarded
  import/render/dispose calls; failures now surface as a warning. Removing the last widget
  also destroys the GridStack instance.
- **CI workflow was unverified.** Confirmed green on `9ad44eb` (276 tests); this push
  re-verifies the 367-test tree.

- **CLI import path was untestable.** `Program` is `internal` with a `private Main`, so the
  `import-from-sqlite` wiring had no tests. Extracted to `LakeImportCommand.ExecuteAsync`
  with injected writers; covered by `LakeImportCommandTests` (5 tests). Mutation-proven:
  making the command ignore `dryRun` fails `DryRun_ReturnsZeroAndLeavesGoldEmpty`.
- **No CI and no single gate command.** Added `scripts/verify.sh` (build + test + format,
  optional `--uat` backfill check) and `.github/workflows/ci.yml`. Observed locally:
  `verify: ok`, 276 tests. **CI itself is unverified** — row 16 of the active plan is
  `not run: requires a push`.
- **Documented a command that does not exist.** `CHANGELOG.md` claimed
  `lake build-gold --rebuild`; the command is `lake rebuild`. Fixed, and
  `DocCommandTests.DocumentedLakeSubcommands_AllExist` now fails if a shipped doc names an
  unknown `lake <subcommand>` (mutation-proven with `lake frobnicate`).
- **Guidance described a non-existent config path.** `.kilo/WORKFLOW.md` pointed at
  `.kilo/agent/*.md`; replaced with the real per-call `model`/`variant` mechanism.
- **Verification rules were honour-system only.** Added a `Verification Protocol` (risk
  tiers 0–4 plus mutation and dry-run recipes) to `AGENTS.md` and `WORKFLOW.md`, a mandatory
  verification ledger to Plan Requirements, and `scripts/check-ledger.sh` which fails a plan
  marked complete while it still has `TODO` rows.
- **Serving-default decision documented.** Sprint 3 approved `ECONDATA_SERVING_STORE=gold` (SQLite only for vectors). The shipped default is `auto`, documented in `README.md` and `docs/DEV_GUIDE.md`. A fresh install and the Web test fixture work before gold exists; `gold` is recommended for production.
- **Startup validation for strict `gold`.** `AnalyticsService` is resolved before `app.Run()`; strict `gold` with no gold file aborts the host with the actionable message. Covered by `StartupValidationTests.StrictGold_WithoutGoldFile_ThrowsBeforeServing`.
- **Analytics UI: Builder widgets.** `growth`, `ranking`, `correlation`, `freshness` have type-list entries, config inputs, and `Build*OptionAsync` renderers wired into the dispatch switch. Overview freshness card is guarded so a failed fetch cannot break the page. Metrics page gained `Derived` and `Latest period`. DTOs are guarded by `AnalyticsDtoJsonTests`.
- **`--dry-run` wrote to gold.** Regression found in validation: the import ran before the `dryRun` check. The guard now returns before any write, reporting source counts from SQLite and gold counts from gold. Covered by `ImportFromSqliteTests.DryRun_WritesNothingToGold`.
- **Parity summary was self-referential.** `SourcesGold` held the observation count, source counts for metrics/sources were read from gold, and `MismatchKeys` was never populated, making the exit-1 branch unreachable. Now compares SQLite against gold on natural keys and reports capped mismatches. Covered by `ImportFromSqliteTests.Import_ReportsSourceVersusGoldParity`.
- **`--write-silver` was a no-op** that printed a false promise (`lake build-gold` then failed with "No silver partitions found."). Now materialises partitions through `WriteSilverFromSqliteAsync`. Covered by `ImportFromSqliteTests.WriteSilver_ThenBuildGold_ReproducesObservations` and end-to-end UAT.
- **Intermittent Core test failure.** `SqliteConnection.ClearAllPools()` removed from `Dispose()` in the remaining test classes; connection strings are unique per test, so pooling per file is harmless. Core suite green over three consecutive full runs.
- **`ECONDATA_SERVING_STORE` implemented for structured analytics only.** Commit `4e6d7cc`.
- **Web/CLI Vectorizer built documents without gold.** Commit `4e6d7cc`.
- **Formatting drift in `AnalyticsService`.** Fixed whitespace-only in `6aa2976`.
- **Analytics SQL failed on DuckDB.** Freshness lag computed in C#; duplicate named placeholder removed. Covered by `GoldAnalyticsFeatureTests`.
- **`lake import-from-sqlite` was broken and untested.** Rewritten to map ids through natural keys. Covered by `ImportFromSqliteTests`.
- **Bronze row count** is now reported in `lake status`.
- **Vectorizer crashes on a gold read error** — catch widened to `Exception when is not OperationCanceledException`. Covered by `VectorizerGoldSourceTests`.
- **`/api/overview` 503s in a lake-only deployment** — guard now also accepts `analytics.UsesGold`. Covered by `OverviewLakeOnlyTests`.
- DuckDB FK constraints versus `ON CONFLICT` upserts — FKs removed from gold DDL.
- Legacy runs writing gold — `PipelineTiers.None` default.
- Injected aggregator ignored on the gold path — `useGold` flag.
- SQLite missing `tiers_written` — column added + additive migration.
- Lake/Overview prerender 500 — fetch moved to `OnAfterRenderAsync`.
- DuckDB `strftime` on VARCHAR dates — explicit `CAST(... AS TIMESTAMP)`.

## Deferred to Sprint 4 — document ingestion

Design already agreed in discussion: raw files + chunk manifests archived in the lake
(bronze/silver), retrieval index (chunk text, FTS5, 768-dim `sqlite-vec`) in SQLite, gold
stays structured-only. Includes deterministic versioned chunking, citation offsets,
hybrid BM25+vector retrieval, and prompt-injection defenses. Not part of this plan.

## Out of scope

- Flipping the serving default to `gold` (decision 3a: `auto` ships; `gold` is documented
  as production-recommended).
- Browser-level click-through (decision 1a).
- Broad decomposition of `GoldTier`, `Builder.razor`, `AnalyticsService`, and the CLI
  switch (decision 5a).
- Sprint 4 document ingestion (decision 7a).
- Bronze synthesis during backfill and a standalone `lake verify` command.
- Moving embeddings off `sqlite-vec`.