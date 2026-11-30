# Repo-Wide Tracker Audit and Fix Program

This plan turns the four improvement trackers into a complete, evidence-backed backlog and
then closes every accepted item with test-backed, verified slices.

## Confirmed decisions

| Decision | Choice |
|---|---|
| Audit scope | Whole repo, production-first. Include `src/`, `sql/`, `config/`, `tests/`, `scripts/`, CI, and docs. Exclude `wwwroot/vendor/**`, `native/**`, and generated `obj/`/`bin/`. |
| Fix appetite | Fix all **accepted** findings in priority order. "Accepted" means the finding has evidence, a concrete proposed fix, and a verification path. Risky/speculative items are recorded as deferred with a reason. |
| Delivery | Phase 1 is a docs-only audit PR. Phase 2 is a series of small Draft PRs stacked on the audit branch. |
| Tiers | T2 for audit analysis and fixes; T1 for mechanical tracker edits; T3 only for schema/query/concurrency design decisions. |
| Branch base | `docs/tracker-audit-2026-11-30` from **fetched `origin/main` at/after merge commit `ba77b655`** (PR #11). Fix branches: `fix|perf|refactor|test|docs/<id>-<slug>`, based on the audit branch. |

## Starting state (verified 2026-11-30)

- PR #11 (`chore/kilo-tracking-harness`) is **merged** into GitHub `main` at merge commit
  `ba77b65553e03ec9a7de3343db648aea0981f210` (merged 2026-11-30T01:13:59Z). It contains the
  four trackers, `.kilo/plugin/append-only-work.ts`, `kilo.jsonc`, and the harness plan.
- The local checkout may be stale. At plan time local `main` was `72b5e52` and the local
  `origin/main` ref was `1f9ff6a`; neither contained the merged trackers. Fetch before branching.
- This plan file is currently untracked. Carry it onto the audit branch and commit it with the
  Phase 1 docs.

Prerequisite check (stop and report if it fails):

```bash
git fetch origin
git ls-remote origin main        # expect ba77b65553e03ec9a7de3343db648aea0981f210
git ls-tree --name-only origin/main .kilo/work/
# expect ABSTRACTIONS.md, ISSUES.md, OPTIMIZATIONS.md, PLAN.md, PROGRESS.md, SIMPLIFICATIONS.md
git switch -c docs/tracker-audit-2026-11-30 origin/main
```

## Goal

1. Populate `.kilo/work/ISSUES.md`, `OPTIMIZATIONS.md`, `SIMPLIFICATIONS.md`, and
   `ABSTRACTIONS.md` with every material improvement candidate found by a defined sweep.
2. Reconcile the existing open items with the new findings.
3. Execute all accepted findings as single-vertical-slice fixes with Tier 0-2 evidence.
4. Leave the trackers reconciled, CI green, and no orphaned or stale items.

## Guardrails

- **Phase 1 edits only `.kilo/work/*.md` plus this plan file.** No source, SQL, config, test,
  script, or other doc edits. The audit PR diff must not touch anything else.
- Use `/tmp/kilo/audit/...` for scratch DBs, lakes, configs, logs, and probe output. The
  canonical `verify.sh`/test-runner artifacts under repo `output/` are expected and gitignored;
  do not introduce new test writes to repo `output/` or `logs/`, and never commit them.
- Trackers are append-only. Use `edit` with the final existing line as the anchor; never use
  `write`, `sed -i`, `rm`, `mv`, or shell redirection against `.kilo/work/`.
- Every finding must carry: ID, priority, evidence (`path:line` and/or command output), impact,
  proposed fix, acceptance criteria, verification tier, status.
- No speculative rewrites. P3/P4 entries need a concrete payoff (removed duplication, fewer
  paths, smaller surface, corrected docs), not taste.
- One fix per Draft PR. No drive-by refactors or broad rename churn.
- The 100% line/branch coverage contract stays. Add tests; never add exclusions to get green.
- Never commit or push to `main`. Draft PRs only; the user merges.

## Phase 0 - Baseline snapshot

Run once before auditing and record the observed output in `.kilo/work/PROGRESS.md`.

```bash
git fetch origin
git switch -c docs/tracker-audit-2026-11-30 origin/main
git rev-parse HEAD        # expect ba77b655... or a descendant
git status --short
dotnet build EconData.slnx
dotnet test EconData.slnx --logger trx --results-directory output/trx
python3 scripts/test-timing.py output/trx
dotnet format EconData.slnx --verify-no-changes
bash scripts/verify.sh --enforce-coverage
bash scripts/verify-ui.sh
python3 scripts/perf/seed.py --db-path /tmp/kilo/audit/perf.db --observations 1000000
ECONDATA_SQLITE_PATH=/tmp/kilo/audit/perf.db bash scripts/perf/measure.sh --label audit-baseline
```

Expected baseline from the prior run: 473 Core + 170 Web tests, 100% lines/branches, 0 build
warnings, format clean, 3 UI tests green. Re-observe rather than trusting this sentence. If the
baseline is already red or flaky, record it in `ISSUES.md` and fix/isolate it before trusting
the audit.

## Phase 1 - Audit (docs-only)

### 1.1 Execution order and sign-off

Run workstreams A1-A14 in order. A14 runs last because it overlaps the others and needs
deduplication. After each workstream, append one sign-off line to `PROGRESS.md`:

```text
- [YYYY-MM-DD] A<n> <name>: <total> checks; clean: <list>; findings: <IDs or "none">.
```

A workstream is done when every listed check has an explicit answer (clean or recorded) and
its material findings are written to the correct tracker.

### 1.2 Workstreams

| ID | Workstream | Primary files | Primary tracker |
|---|---|---|---|
| A1 | Core data path and idempotency | `src/EconData.Core/Data/**`, `Lake/**`, `Transform/DataTransformer.cs`, `Cli/PipelineRunner.cs` | ISSUES / OPTIMIZATIONS |
| A2 | Schema and migrations | `sql/**`, `Data/SchemaInitializer.cs`, `Lake/DuckDbSchema.cs`, `Configuration/Vocabulary.cs` | ISSUES / OPTIMIZATIONS / SIMPLIFICATIONS |
| A3 | Query performance and analytics | `Analytics/**`, `Aggregation/**`, `Catalog/CoverageReader.cs`, `Web/Services/{ReadThroughCache,WebReadModel,WebDataClient}.cs` | OPTIMIZATIONS |
| A4 | Store parity (SQLite/DuckDB) | Dual implementations in analytics, aggregation, coverage, lake | ISSUES |
| A5 | Extraction and transform | `Extraction/**`, `Transform/**`, `Entities/**` | ISSUES / SIMPLIFICATIONS |
| A6 | Configuration, catalog, entities | `Configuration/**`, `config/*.json`, `Entities/EntitySeed.cs` | ISSUES / SIMPLIFICATIONS |
| A7 | CLI and pipeline orchestration | `src/EconData.Cli/**`, `Core/Cli/**` | ISSUES / SIMPLIFICATIONS |
| A8 | Web API and services | `src/EconData.Web/Program.cs`, `Endpoints/**`, `Services/**` | ISSUES / OPTIMIZATIONS / SIMPLIFICATIONS |
| A9 | Blazor UI and static assets | `Components/**`, `wwwroot/js/**`, `wwwroot/app.css` | ISSUES / OPTIMIZATIONS / SIMPLIFICATIONS |
| A10 | AI, RAG, vector | `Ai/**`, `Catalog/**`, `Rag/**`, `Chat/**` | ISSUES / OPTIMIZATIONS |
| A11 | Diagnostics, logging, observability | `Diagnostics/**`, `Logging/**`, Web log services | ISSUES / SIMPLIFICATIONS |
| A12 | Tests, scripts, CI | `tests/**`, `scripts/**`, `.github/workflows/ci.yml` | ISSUES / OPTIMIZATIONS |
| A13 | Docs and config drift | `README.md`, `EXPLAINER.md`, `AGENTS.md`, `.kilo/WORKFLOW.md`, `docs/**`, `CHANGELOG.md` | ISSUES / SIMPLIFICATIONS |
| A14 | Cross-cutting code health | `src/**` excluding vendor/native | SIMPLIFICATIONS / ABSTRACTIONS |

### A1. Core data path and idempotency

Scope: `Data/BulkUpsert.cs`, `DatabaseLoader.cs`, `RegistryRows.cs`, `CodeMap.cs`,
`SchemaInitializer.cs`, `Lake/{BronzeTier,SilverTier,GoldTier,GoldRebuilder,GoldTier.Import}.cs`,
`Transform/DataTransformer.cs`, `Cli/PipelineRunner.cs`.

Check:

1. **Rerun safety.** Load the same fixture twice; compare counts for observations, entities,
   aliases, memberships, metrics, synonyms, and sources. Expect zero deltas on the second run.
2. **Transaction integrity.** Every multi-table write is atomic per metric. Inject a failure
   mid-load and verify no partial rows remain; canceled runs leave a usable store.
3. **Write efficiency.** Chunk sizes, parameter counts, prepared-statement reuse, connection
   lifetime, WAL/busy_timeout/synchronous settings.
4. **Cross-store invariants.** SQLite and gold/DuckDB enforce the same uniqueness and
   derived-aggregate rules; `lake import-from-sqlite` is repeatable.
5. **Lake lifecycle.** Bronze -> silver -> gold regeneration is deterministic; rebuild-and-swap
   leaves no temp/orphan files on success or failure.
6. **Failure isolation.** One metric/source failing does not corrupt other metrics; partial
   outcomes are reported correctly.

Evidence: `tests/Shared/SeededPipeline`, `DatabaseLoaderIntegrationTests`,
`ImportFromSqliteTests`, `LakeTierTests`; scratch CLI runs with `--db-path` and `--lake-dir`
under `/tmp/kilo/audit/`; Python `sqlite3` count queries (stdlib is available; the `sqlite3`
CLI is not installed).

Record: correctness bugs -> ISSUES; write-path wins -> OPTIMIZATIONS; duplicate persistence
paths -> SIMPLIFICATIONS.

### A2. Schema and migrations

Scope: `sql/sqlite/schema.sql`, `sql/duckdb/schema.sql`, `Data/SchemaInitializer.cs`,
`Lake/DuckDbSchema.cs`, `Configuration/Vocabulary.cs`.

Check:

1. **Object parity.** Tables, columns, views, indexes, and triggers have the same purpose on
   both stores; intentional differences are identified and documented.
2. **Index coverage.** Compare predicates in `AnalyticsQueries`, `AggregationSql`,
   `CoverageReader`, and the loaders with existing indexes. List missing composites and
   redundant indexes.
3. **Migration.** Fresh v0 -> v2, v1 -> v2, and rerun are correct; backup file appears; an
   injected failure rolls back and leaves a usable DB; `foreign_key_check` is clean.
4. **Dead schema.** Tables/views/columns no code reads; code reading columns absent from DDL;
   views that duplicate other views.
5. **Types and constraints.** Date storage, nullability, defaults, FKs, and closed vocabularies
   are validated in code, not only DDL.
6. **Bootstrap order.** Schema creation plus registry seeding is FK-safe and repeatable.

Evidence: `SchemaInitializerTests`, `SchemaParityTests`, `StoreParityTests`; Python `sqlite3`
to dump `sqlite_master`, `PRAGMA table_info`, `PRAGMA index_list`, `PRAGMA foreign_key_check`;
DuckDB via `DuckDbSchema` and gold tests. `check-db` against a scratch `--db-path`.

Record: correctness -> ISSUES; indexes -> OPTIMIZATIONS; dead objects -> SIMPLIFICATIONS;
shared DDL patterns -> ABSTRACTIONS.

### A3. Query performance and analytics

Scope: `Analytics/AnalyticsService.cs` (687 lines), `AnalyticsQueries.cs`,
`Aggregation/AggregationSql.cs`, `Catalog/CoverageReader.cs`,
`Web/Services/{ReadThroughCache,WebReadModel,WebDataClient}.cs`, API read endpoints.

Check:

1. **N+1 and per-row queries.** Loops issuing SQL, commands recreated per entity, repeated
   lookups that could be one query.
2. **Scans and CTE duplication.** Latest-per-series, growth, ranking, correlation, freshness,
   snapshot; confirm `EXPLAIN QUERY PLAN` uses indexes rather than full scans.
3. **Materialization.** Unbounded lists, in-memory sorting, large payloads, missing pagination
   limits, streaming where it matters.
4. **Cache correctness.** Key completeness, TTL, invalidation after a pipeline, lake switch,
   stampede behavior.
5. **Engine behavior.** DuckDB pushdown vs materialization; connection reuse and pool
   contention.
6. **Existing aggregation target.** Test a composite `(metric_id, entity_id)` index and/or an
   alternate CTE shape. Record p50/p95 on the 200-member/24k fixture and the 400-member/48k
   fixture before and after; do not claim a win without numbers.
7. **Perf harness.** Seed and measure with `scripts/perf/seed.py` and
   `scripts/perf/measure.sh`; keep the label and fixture identical for comparisons.

Evidence: `/tmp/kilo/audit/perf.db`, `scripts/perf/measure.sh --label audit-baseline`, Python
`sqlite3` `EXPLAIN QUERY PLAN` for each hot query, `GoldAnalytics*` tests for DuckDB plans.

Record: measured wins -> OPTIMIZATIONS with before/after; wrong results -> ISSUES; duplicated
queries -> SIMPLIFICATIONS; shared query seams -> ABSTRACTIONS.

### A4. Store parity

Scope: SQLite vs DuckDB implementations of analytics, aggregation, coverage, lake; parity tests.

Check:

1. Latest snapshot tie-break (raw wins), aggregate/placeholder inclusion, freshness raw-only,
   ranking exclusions.
2. Ordering, nulls, rounding, date formatting, growth math, correlation self-pair.
3. Serving modes: sqlite-only, gold-only, lake-missing, schema-only, corrupt gold.
4. `lake import-from-sqlite` row counts and derived aggregates match the source.
5. Missing DB/lake error messages and status codes are consistent across stores.

Evidence: `dotnet test EconData.slnx --filter "FullyQualifiedName~Parity|FullyQualifiedName~GoldAnalytics|FullyQualifiedName~LakeTier|FullyQualifiedName~ServingMode"`;
scratch import/status/doctor runs.

Record: divergences -> ISSUES; duplicated implementation -> SIMPLIFICATIONS.

### A5. Extraction and transform

Scope: `Extraction/{HttpJsonFetcher,DBnomicsExtractor,FredExtractor,EiaExtractor,CompositeSeriesSource}.cs`,
`Transform/{PeriodParser,UnitNormalizer,DataTransformer}.cs`, `Entities/EntityResolver.cs`.

Check:

1. **HTTP.** Timeout, retry/backoff, transient vs permanent failures, cancellation, handler and
   response disposal, status-code handling, user agent.
2. **Parsing.** Nulls, missing fields, duplicates, out-of-order data, provider-specific shape
   quirks, numeric/date coercion.
3. **Periods.** All supported frequencies and edge labels; invalid period behavior.
4. **Units.** Mapping coverage, fallback behavior, conversion precision, unknown units.
5. **Entities.** Alias normalization (case/whitespace), conflicts, deterministic precedence,
   membership consistency.
6. **Composite source.** Per-source failure isolation, partial results, cancellation.

Evidence: `StubHttpHandler`, fake sources, provider unit tests; `rg` for retry/disposal/catch
patterns. Do not call live providers during the audit; inspect code and tests.

Record: correctness -> ISSUES; duplicate provider logic -> SIMPLIFICATIONS; shared fetch/parse
contract -> ABSTRACTIONS.

### A6. Configuration, catalog, entities

Scope: `Configuration/**`, `config/metrics.json`, `config/entities.json`,
`config/appsettings.example.json`, `Entities/EntitySeed.cs`.

Check:

1. **Validation.** Duplicate metric/entity ids, aliases, codes, invalid frequency/unit/source
   params, missing required fields, actionable messages.
2. **Precedence/defaults.** Env var precedence, defaults, example-config parity, no secrets.
3. **Dead and undocumented options.** Options read nowhere; options read but absent from the
   example and docs.
4. **Catalog invariant.** Adding a metric is a config-only change; unknown source/params fail
   clearly.
5. **Entity integrity.** Canonical codes stable, aliases unique, no orphan memberships.
6. **Load cost.** Repeated parsing, unnecessary allocation on startup.

Evidence: copy configs to `/tmp/kilo/audit/config`, mutate to invalid shapes, run loaders/tests;
`rg` each option name across `src/`.

Record: validation bugs -> ISSUES; dead options -> SIMPLIFICATIONS; validation boundary ->
ABSTRACTIONS.

### A7. CLI and pipeline orchestration

Scope: `src/EconData.Cli/{Program.cs,CliCommands.cs,Commands/**}`, `Core/Cli/**`,
`Web/Services/PipelineJobExecutor.cs` for parity.

Check:

1. **Argument parsing.** Unknown flags, missing values, repeated flags, `--`, negative numbers,
   quoted paths, exit codes 0/1/2, stderr vs stdout.
2. **Cancellation.** Ctrl+C during pipeline, lake, chat, and vectorize; clean state, no hang.
3. **Dry-run/preview.** `lake import-from-sqlite --dry-run` and similar paths do not mutate;
   tier flags match the Web job flags.
4. **Duplication.** CLI command logic repeated in the Web executor; identify a single contract.
5. **Status/progress.** Counts, terminal outcomes, log destinations, quiet/verbose behavior.
6. **Selection semantics.** `--metrics all`, lists, empty/invalid selections, entity filters.

Evidence: run each command in `/tmp/kilo/audit/cli` with `--db-path`, `--lake-dir`,
`--output-dir`; capture `$?`; `ArgumentsTests`, `CliProgramTests`, `PipelineSelectionTests`,
`PipelineRunnerTests`.

Record: bugs -> ISSUES; duplication -> SIMPLIFICATIONS; shared pipeline contract -> ABSTRACTIONS.

### A8. Web API and services

Scope: `src/EconData.Web/Program.cs` (330 lines; all `/api/*` currently inline),
`Endpoints/EndpointResults.cs`, `Services/**`.

Check:

1. **Endpoint inventory.** Every endpoint has the DB-available guard, input validation, correct
   status code, consistent error shape, cancellation token, and content type.
2. **Known item: endpoint split.** Move `/api/*` maps into `Endpoints/*` registration modules;
   share the `StoreAvailable` predicate and `EndpointResults.DatabaseUnavailable`. JSON shapes
   and tests must not change.
3. **Job lifecycle.** Single-job invariant, start/stop/status races, cancellation/disposal,
   terminal states, no leaked tasks or disposed CTS use.
4. **Cache/read model.** Invalidation after jobs, TTL, key completeness, lake switch, stampede,
   missing-DB and lake-only behavior.
5. **Serialization.** Source-gen context completeness, nullability, stable DTO shapes.
6. **CSV export.** Escaping, encoding, injection, large result sets.
7. **Static assets.** Cache/compression headers, missing files, path traversal, vendor lazy
   loading.
8. **Logs.** Thread-safe sink, filter correctness, bounded memory, retention.

Evidence: `rg "Map(Get|Post|Put|Delete)" src/EconData.Web/Program.cs`; API, job, cache,
read-model, lake-endpoint, and dashboard tests; curl against a scratch host with
`ECONDATA_SQLITE_PATH` and `ECONDATA_LAKE_DIR` under `/tmp/kilo/audit/`.

Record: bugs -> ISSUES; cache/read wins -> OPTIMIZATIONS; endpoint split -> SIMPLIFICATIONS +
ABSTRACTIONS.

### A9. Blazor UI and static assets

Scope: `Components/**`, `wwwroot/js/**`, `wwwroot/app.css`; exclude `wwwroot/vendor/**`.

Check:

1. **Disposal.** Timers, subscriptions, JS interop, and `CancellationTokenSource` are disposed;
   no work after disposal.
2. **Duplication.** Shared fetch/loading/error patterns across pages; extract only when it
   reduces real complexity and stays testable.
3. **Component size.** `Builder.razor` (862 lines), `Runner.razor` (501), and similar pages;
   split by responsibility only where a seam exists.
4. **States.** Loading, empty, error, missing DB, and lake-only states; retry affordances.
5. **Dashboard.** Layout persistence atomicity, corrupt-file recovery, debounce, multi-tab
   behavior, widget factory errors.
6. **JS.** Asset loader, dashboard init/dispose/resize, interop error handling, double init.
7. **Accessibility basics.** Labels, focus, keyboard operation, aria on interactive controls.
8. **Perf.** Re-render loops, chart/table payload size, lazy loading.

Evidence: `rg "IDisposable|IAsyncDisposable|InvokeAsync|StateHasChanged|IJSRuntime|Timer|PeriodicTimer" src/EconData.Web/Components`;
UI tests, `bash scripts/verify-ui.sh`, manual browser check for any visual claim.

Record: bugs -> ISSUES; perf -> OPTIMIZATIONS; splits/shared components -> SIMPLIFICATIONS +
ABSTRACTIONS.

### A10. AI, RAG, vector

Scope: `Ai/{LLMClient,OllamaEmbedder}.cs`, `Catalog/{VectorStore,Vectorizer,CoverageReader,DocumentFormatting}.cs`,
`Rag/RagAnswerer.cs`, `Chat/**`.

Check:

1. **Embedding contract.** 768 dimensions enforced end-to-end; provider/model mismatch errors
   are actionable.
2. **Vector store.** Table lifecycle, upsert/delete, stats, `sqlite-vec` load failure handling,
   no full-table materialization.
3. **Retrieval.** Document chunking/format, top-k, score threshold, dedupe, empty results.
4. **Chat.** Tool validation, prompt/token budget, malformed model output, retries/timeouts/
   cancellation.
5. **Ollama down.** CLI and Web degrade gracefully without hangs; message is actionable.
6. **Tool safety.** Fixed parameterized queries only; no model-controlled SQL or paths.
7. **Cost/latency.** Repeated embedding, batch size, caching opportunities.

Evidence: `StubChatModel`, `StubEmbedder`, failure-injection tests, `RagAnswererTests`,
`Vectorizer*Tests`, `Chat*Tests`; `rg "768|topK|TopK|nomic|sqlite-vec|EmbeddingException"`.

Record: bugs -> ISSUES; latency/cost -> OPTIMIZATIONS; provider boundary -> ABSTRACTIONS.

### A11. Diagnostics, logging, observability

Scope: `Diagnostics/**`, `Logging/LoggingSetup.cs`, `Web/Services/{InMemoryLogSink,HttpLogFilter,LogEntry}.cs`.

Check:

1. **Doctor/check-db coverage.** Missing schema, version mismatch, missing extension, missing/
   corrupt lake, gold mismatch; each returns an actionable diagnosis.
2. **Log quality.** Levels, noise, duplicate messages, exception logged once, no secrets or
   sensitive paths.
3. **Log files.** Location, rotation/growth, concurrent writes, bounded in-memory sink.
4. **HTTP log filter.** Correct status/duration/category; no body logging.
5. **Startup validation.** Fail fast with a clear message; no silent fallback.

Evidence: run `doctor` and `check-db` against healthy and deliberately broken scratch stores;
inspect `/tmp/kilo/audit/logs`; diagnostics tests.

Record: gaps -> ISSUES; noise/duplication -> SIMPLIFICATIONS; log I/O -> OPTIMIZATIONS.

### A12. Tests, scripts, CI

Scope: `tests/**`, `scripts/**`, `.github/workflows/ci.yml`.

Check:

1. **Flakiness.** `Task.Delay`, `Thread.Sleep`, wall-clock assertions, ordering assumptions,
   fixed ports, shared env/files.
2. **Hermeticity.** No repo `output/`/`logs/` writes; temp cleanup; no global SQLite pool clears.
3. **Parity coverage.** Both engines for analytics/aggregation/coverage/lake; schema parity.
4. **Test strength.** Absence/dry-run tests have mutation proof; coverage exclusions are
   minimal and justified.
5. **Speed.** `scripts/test-timing.py` for the slowest tests/classes; split only if
   behavior-preserving.
6. **Script robustness.** `bash -n scripts/*.sh`; `set -euo pipefail`, quoting, temp dirs, trap
   cleanup, exit codes. `shellcheck` is not installed; record it as un-runnable.
7. **CI.** Cache keys, required checks, permissions, concurrency, timeouts, artifact retention,
   UI-test gating.
8. **Skipped tests.** Every skip has a reason and a CI path that runs it.

Evidence: full test run with TRX, `python3 scripts/test-timing.py`, `rg` for flaky patterns,
`bash -n`, read `.github/workflows/ci.yml`.

Record: flakiness/gaps -> ISSUES; speed -> OPTIMIZATIONS; harness duplication -> SIMPLIFICATIONS
+ ABSTRACTIONS.

### A13. Docs and config drift

Scope: `README.md`, `EXPLAINER.md`, `AGENTS.md`, `.kilo/WORKFLOW.md`, `docs/**`, `CHANGELOG.md`.

Check:

1. **Commands.** Every documented command/flag exists and works (Tier 3). No stale commands.
2. **Architecture claims.** File paths, module boundaries, and store behavior match the code and
   tests.
3. **Config docs.** Keys, defaults, and env vars are accurate.
4. **Links and duplication.** Dead links; duplicated guidance across docs that has already
   drifted; stale sprint/plan references.
5. **CHANGELOG.** User-facing changes covered; dates/versions consistent.

Evidence: run documented commands once; `rg` for documented symbols/paths; manual link check.

Record: doc bugs -> ISSUES; duplication -> SIMPLIFICATIONS; doc structure -> ABSTRACTIONS.

### A14. Cross-cutting code health

Scope: `src/**` excluding vendor/native/generated. Hotspots: `GoldTier.cs` (855 lines),
`Builder.razor` (862), `AnalyticsService.cs` (687), `Runner.razor` (501),
`PipelineRunner.cs` (393), `ChatOrchestrator.cs` (383), `Program.cs` Web (330).

Check:

1. **Dead code.** Unused members/usings/files, unreachable branches, compiler warnings (baseline
   is zero, so keep it zero).
2. **Duplication.** SQL, path resolution, error mapping, retries, validation, date/number
   formatting.
3. **Size and cohesion.** Split only along real seams that improve testability or reduce
   coupling; do not split for line-count cosmetics.
4. **Async.** `.Result`/`.Wait`, fire-and-forget, `Task.Run`, `ConfigureAwait` consistency,
   cancellation propagation.
5. **Disposables.** `using`/`await using`, `HttpClient` lifetime, connections, timers, CTS.
6. **Error handling.** Broad or swallowed catches, log-and-throw duplication, exception messages.
7. **Nullability/style.** `!`, suppressions, magic numbers/strings, culture-sensitive
   comparisons, `DateTime` vs `DateOnly`, time zones.
8. **Public surface.** `IReadOnly*`, records, static methods, naming, internal visibility.

Evidence: `dotnet build EconData.slnx`; `rg` for the patterns above; manual review of the
hotspots.

Record: dead code/duplication -> SIMPLIFICATIONS; seams -> ABSTRACTIONS; real bugs -> ISSUES.

### 1.3 Finding format and severity

Append a dated section to each tracker:

```markdown
## Audit 2026-11-30 - <workstream>
```

Each entry:

```markdown
- **[ID] [P<n>] Title.** Evidence: `path:line` and/or command output. Impact: ... Proposed fix:
  ... Acceptance: ... Verification: Tier <n>. Status: open.
```

- IDs: `ISS-001`, `OPT-001`, `SIM-001`, `ABS-001`, incrementing within each file. Check the
  file first; the seeded trackers currently have no IDs.
- Priorities:
  - **P0** data loss/corruption, security, or a broken required workflow.
  - **P1** realistic correctness bug, race, migration risk, or a test gap that hides failures.
  - **P2** measured performance/cost issue.
  - **P3** simplification/abstraction with a concrete payoff and low risk.
  - **P4** docs/tests polish that fixes a real error.
- Cap: at most 8 new material entries per workstream (about 60 total). If more are found, keep
  the top 8 and add one rollup bullet naming the rest. Quality over volume.
- Every P2 needs a measured baseline. Every P3 needs a concrete reduction (files, paths,
  duplicated SQL, public surface) and a test-backed plan. Every P4 must correct an actual
  inaccuracy, not reword.
- If a finding turns out invalid, append `[INVALID]` with the evidence; never delete it.
- If a finding needs a design decision (schema, public API, concurrency), mark
  `needs-decision` and do not fix it blind.

### 1.4 Reconcile existing open items

Do not duplicate these; keep them and queue them in Phase 2:

- Aggregation CTE/index performance target (`OPTIMIZATIONS.md`, `ISSUES.md`).
- Vector coverage perf measurement (`OPTIMIZATIONS.md`).
- Test polling windows in `JobApiTests.WaitForTerminalAsync` and
  `GoldConnectionPoolTests.BoundsConcurrency` (`OPTIMIZATIONS.md`, `ISSUES.md`).
- Web endpoint split (`SIMPLIFICATIONS.md`, `ABSTRACTIONS.md`).
- Deferred P2-14 chat streaming and P2-15 tree-shaken ECharts stay deferred; do not fix them
  unless the user explicitly reopens them.
- Coverage exclusions in `scripts/coverage-exclusions.txt`: review under A12; remove an
  exclusion only when the corresponding branch is made reachable and tested.

### 1.5 Phase 1 verification and PR

- All A1-A14 have a sign-off line in `PROGRESS.md`.
- Every new open entry has ID, priority, evidence, impact, proposed fix, acceptance, and
  verification tier. Spot-check with `rg "^- \*\*\[(ISS|OPT|SIM|ABS)-"` and a manual read.
- The diff is docs-only:
  `git diff --stat origin/main...HEAD` lists only `.kilo/work/*.md` plus this plan file.
- `git diff --check` is clean; `git status --short` is clean after commit.
- Commit: `docs(kilo): audit repo and populate improvement trackers`.
- Push `docs/tracker-audit-2026-11-30` and open a Draft PR with:
  - counts by tracker and priority;
  - the top 10 findings;
  - existing items retained;
  - the Phase 0 baseline and Phase 1 verification ledger rows;
  - an explicit note that fixes follow as stacked Draft PRs.

## Phase 2 - Fix execution

### 2.1 Queue construction and order

Build the queue from the trackers after Phase 1. Order:

1. New **P0** issues.
2. New **P1** issues, including flaky tests that hide failures.
3. Existing scoped items already in the trackers: endpoint split, test polling gates,
   aggregation index/CTE, vector coverage measurement.
4. New **P2** optimizations with a measured baseline.
5. New **P3** simplifications/abstractions that are low-risk and test-backed.
6. New **P4** docs/tests corrections.

Within a priority, prefer items that unlock others or reduce risk across stores. If two items
conflict, record the dependency in `PROGRESS.md` and fix the dependency first.

### 2.2 Per-fix loop

For each queue item:

1. Create a branch from the audit branch: `fix|perf|refactor|test|docs/<id>-<slug>`.
2. Append a fix card to `PROGRESS.md`: ID, branch, acceptance criteria, test plan, verification
   tier, current step.
3. **Test first.** Add or extend tests that express the fix. For correctness, watch them fail for
   the right reason. For absence/dry-run/no-op assertions, perform the Tier 1 mutation proof.
4. Implement the minimum production change.
5. Shrink: re-read the full diff, remove dead/speculative code, keep the slice cohesive.
6. Verify with the matrix below.
7. Append a tracker status update: `- [YYYY-MM-DD] [DONE] <ID>: <summary>; commit <sha>; evidence: <commands>.`
   If partial, use `[PARTIAL]` and state what remains. If deferred/invalid, use `[DEFERRED]` or
   `[INVALID]` with the reason.
8. Commit with a conventional message and open a Draft PR:
   `gh pr create --draft --base docs/tracker-audit-2026-11-30`.
9. If the audit PR is already merged, rebase on `origin/main`, retarget the PR with
   `gh pr edit <n> --base main`, and re-run the required checks.

Stop and split if a fix touches more than roughly 400 changed lines or more than three
projects, or if it needs a schema migration, a public API change, a new dependency, or a
concurrency redesign. Write the design note and escalate to T3 instead of improvising.

### 2.3 Verification matrix

| Change type | Required evidence |
|---|---|
| Core / CLI / cross-cutting | `dotnet build EconData.slnx` (0 warnings), targeted Core test filter, `dotnet format ... --verify-no-changes`, full test suite before PR |
| Web API / services | Build, targeted Web test filter, format, full suite before PR |
| Blazor UI / JS | Above plus `bash scripts/verify-ui.sh` |
| Schema / data path | Above plus `check-db` on a scratch `--db-path`, `lake status`, `doctor` on a scratch lake, parity test filters |
| Analytics / lake | Both-engine parity filters (SQLite + DuckDB) |
| Performance | `scripts/perf/seed.py` + `scripts/perf/measure.sh` before/after on the same fixture; record p50/p95 |
| Absence / dry-run / no-op | Tier 1 mutation proof: break the guard, watch the test fail, restore, watch it pass |
| Docs | Tier 3: run every documented command once or point to the test that covers it |

Coverage stays at 100% lines/branches. If a fix adds reachable code, add tests. Do not add
exclusions to pass `verify.sh --enforce-coverage`.

### 2.4 Program exit criteria

- Every open tracker entry is `[DONE]`, `[DEFERRED]` with a reason, or `[INVALID]` with evidence.
- All accepted P0/P1 items are fixed.
- All P2 items either have before/after numbers or a recorded baseline and a deferral reason.
- P3/P4 items are fixed or deferred; no orphan IDs or contradictory cross-references.
- For every fix PR: `gh pr checks <n>` green for the required checks; verification ledger rows
  contain observed output, not claims.
- Final full run: `bash scripts/verify.sh --enforce-coverage`, `bash scripts/verify-ui.sh` (if
  UI touched), `bash scripts/check-ledger.sh`, `dotnet format ... --verify-no-changes`.
- Repo `output/`/`logs/` untouched by tests; tree clean; no `TODO`/`FIXME` left behind.
- `PROGRESS.md` holds the final summary: workstreams, finding counts, fixes and PR URLs, tier
  split, commands run, and checks that could not run.

## Verification ledger

| Deliverable | Command | Expected | Observed |
|---|---|---|---|
| A1-A14 audited | Sign-off lines in `PROGRESS.md` | 14 lines, each with checks and findings | TODO |
| Trackers populated | `rg "^- \*\*\[(ISS|OPT|SIM|ABS)-" .kilo/work` | Every entry has ID/priority/evidence/acceptance | TODO |
| Audit diff is docs-only | `git diff --stat origin/main...HEAD` | Only `.kilo/work/*.md` plus this plan file | TODO |
| Audit PR open | `gh pr view --json url,isDraft,state` | Draft PR URL | TODO |
| Existing items retained | Read the four trackers | Aggregation, vector timing, polling, endpoint split present | TODO |
| Each fix verified | Per-fix commands from the matrix | Ledger row with observed output | TODO |
| Coverage contract | `bash scripts/verify.sh --enforce-coverage` | 100% lines/branches, `verify: ok` | TODO |
| Browser suite | `bash scripts/verify-ui.sh` | 3/3 green when UI touched | TODO |
| CI checks | `gh pr checks <n>` | All required checks green | TODO |
| Program complete | Exit criteria above | No open accepted items, trackers reconciled | TODO |

## Target files

| Path | Change |
|---|---|
| `.kilo/work/ISSUES.md` | Append audit correctness/robustness/test findings and fix statuses. |
| `.kilo/work/OPTIMIZATIONS.md` | Append measured perf/cost findings and before/after results. |
| `.kilo/work/SIMPLIFICATIONS.md` | Append dead-code/duplication/complexity findings and results. |
| `.kilo/work/ABSTRACTIONS.md` | Append boundary/interface findings and results. |
| `.kilo/work/PLAN.md` | Record this program as the active plan and archive it when done. |
| `.kilo/work/PROGRESS.md` | Workstream sign-offs, fix cards, evidence, final summary. |
| `.kilo/plans/1796001351631-repo-wide-tracker-audit-and-fix-program.md` | This plan; commit on the audit branch. |
| `CHANGELOG.md` | Only for user-facing fixes. |
| Source, SQL, config, tests, scripts, docs | Per finding; no files pre-committed by this plan. |

## Out of scope

- `wwwroot/vendor/**`, `native/sqlite-vec/**`, generated `obj/`/`bin/` code.
- New data sources/providers, new UI frameworks, JS toolchains, or bundlers.
- P2-14 chat token streaming and P2-15 tree-shaken ECharts (deferred).
- Bronze/silver re-architecture or `sqlite-vec` rebuild/replacement.
- Coverage target changes; 100% stays.
- Committing to `main` or merging PRs; the user reviews and merges.
- Cosmetic naming/formatting churn with no behavioral, duplication, or testability payoff.

## Risks and stop rules

- **Baseline is red or flaky.** Record it, isolate the cause, and fix the blocker before trusting
  audit results.
- **A P0 data-loss/security issue appears during the audit.** Record it immediately in
  `ISSUES.md`; do not fix it in the docs-only audit PR. It becomes the first Phase 2 item.
- **A finding needs a schema/public-API/concurrency decision.** Mark `needs-decision`, write a
  short T3 design note, and do not guess.
- **A finding is invalid or already fixed.** Append `[INVALID]` with evidence; never delete
  history.
- **A fix would drop coverage.** Add tests; do not add exclusions or skip checks.
- **The audit produces too much noise.** Enforce the 8-per-workstream cap and roll up minor
  observations; the tracker is a backlog, not a diary.
- **Fix PRs conflict on tracker lines.** Rebase on the audit branch/main and resolve by keeping
  both appended bullets; never rewrite earlier entries.

## Open questions

None. The three scope decisions are confirmed above. If a new decision surfaces during
execution, record it in `ISSUES.md` with `needs-decision` and stop that item only.
