# Phase 2 - Fix Execution and Documentation Refresh

Phase 1 (repo-wide tracker audit) is complete and merged. This plan executes the resulting
backlog and refreshes the documentation.

Source of record for findings: `.kilo/work/{ISSUES,OPTIMIZATIONS,SIMPLIFICATIONS,ABSTRACTIONS}.md`.
Read the tracker entry for every ID before starting its slice; the tables below carry only the
IDs and slice boundaries.

## Status and starting state (verified 2026-11-30)

- PR #12 (`docs/tracker-audit-2026-11-30`) is **merged** into `main` at
  `e6925471432f6dbe642a3b463039e58c0951e22a` (merged 2026-11-30T02:12:16Z).
- `origin/main` at `e692547` contains the six `.kilo/work/` trackers, the append-only harness,
  and 81 audit findings: 66 `ISS`, 6 `OPT`, 5 `SIM`, 4 `ABS`.
- There are 4 pre-existing open items without IDs: aggregation perf, vector perf, test
  polling windows, Web endpoint split.
- The local checkout may be stale. At plan time local `main` was `72b5e52` and the local
  `origin/main` ref was `ba77b655`; neither contained the merged audit. Fetch before branching.

Prerequisite (stop and report if it fails):

```bash
git fetch origin
git ls-remote origin main                 # expect e692547... or a descendant
git ls-tree --name-only origin/main .kilo/work/
# expect ABSTRACTIONS.md, ISSUES.md, OPTIMIZATIONS.md, PLAN.md, PROGRESS.md, SIMPLIFICATIONS.md
git switch -c chore/phase2-preflight origin/main
```

If the local `main` cannot be updated safely, create a worktree from `origin/main` instead of
overwriting the stale checkout.

## Confirmed decisions

| Decision | Choice |
|---|---|
| Scope | All 81 audit findings plus the 4 pre-existing open items. Nothing is silently dropped. |
| Order | P1 data safety and correctness first; P2 robustness/config/schema/CLI/Web/AI; measured perf; tests/CI; structural refactors last; final documentation refresh. |
| Delivery | One cohesive slice per Draft PR, branched from `origin/main`. Stack only when a slice depends on an unmerged slice; rebase on the dependency otherwise. |
| Docs | Each fix PR updates the docs it changes (Tier 3). A final docs-only PR refreshes every doc and closes the remaining drift. |
| Coverage | 100% lines/branches stays. Add tests; never add exclusions or lower thresholds. |
| Main | Never commit or push to `main`. Draft PRs only; the user reviews and merges. |

## Decision register for `needs-decision` findings

These are the plan-of-record defaults. If implementation finds a contradiction, stop that
slice, append `needs-decision` to the tracker entry, and do not improvise.

| Finding | Decision |
|---|---|
| ISS-003 | Reconcile natural keys absent from config in the same transaction as the upsert; config is the source of truth. If a deletion would remove non-config data, document append-only instead. |
| ISS-005 | Write bronze/silver to a temp file and atomically move; quarantine/skip an unreadable partition with a warning naming the metric. `lake status` stays successful. |
| ISS-006 | Record per-tier outcomes in the pipeline summary and logs; report SQLite-committed rows plus an explicit gold failure. No new SQL column unless the summary cannot carry it. |
| ISS-007 | Sweep stale `econdata.rebuild.*` / `.econdata-import-*` stage files on startup; make entity registration plus observations one transaction where it does not break auto-registration. |
| ISS-008 | Drop the vocabulary CHECKs from the fresh SQLite DDL; keep code-side `Vocabulary` validation; assert fresh-init equals migrated-to-v2 schema. |
| ISS-014 | Compare a per-table value checksum (or per-metric aggregate) during import/staged rebuild; a mismatch leaves live gold untouched. |
| ISS-016 | Retry only 408/429/5xx and transport/JSON errors; honor `Retry-After`; route DBnomics through the shared `HttpJsonFetcher`. |
| ISS-018 | Warn and count period/value length mismatches; never truncate silently. |
| ISS-019 | Keep the curated entity name; add the provider alias to the existing canonical code without overwriting it. |
| ISS-020 | Distinguish no-row from query failure; propagate or skip with a warning; never register an unknown entity after a DB error; cache misses. |
| ISS-023 | Add `Vocabulary.Aggregations` (`sum`/`mean`/`none`); validate at catalog load; align the SQLite CHECK with the validated set. |
| ISS-024 | Wire `RAG_RECENT_POINTS` into the vectorize recent-points setting; remove `pipeline_settings` from config/docs/example unless a real consumer is found. Default: remove. |
| ISS-025 | Install a CTS + `Console.CancelKeyPress`; thread the token through every command; return 130; make tier writes atomic (depends on ISS-001/ISS-005). |
| ISS-026 | Reject `--dry-run` on commands that do not implement preview (exit 2). Keep `lake import-from-sqlite --dry-run`. |
| ISS-027 | Per-command allowlists and required values; real `--` handling; unknown flag/missing value exits 2 with no writes. |
| ISS-029 | Dispose the prior/terminal CTS; cancel and await the running task on `ApplicationStopping`. |
| ISS-030 | Quote CR/LF and neutralize formula-leading fields in CSV export. |
| ISS-031 | Point the 202 `Location` header at `/api/jobs/current` (single-job service); do not add a new status endpoint. |
| ISS-034 | Rename a corrupt layout to `.corrupt-<utc>.bak`, surface a warning, and suppress autosave until acknowledged. |
| ISS-035 | Allow an empty widget list; use the default layout only when the file is missing. |
| ISS-041 | Persist a revision and compare-and-swap under the store gate; report a conflict instead of overwriting. |
| ISS-042 | Add `RAG_MIN_SIMILARITY` (default `0.35`, configurable); below-threshold queries return `NoContextAnswer` with no LLM call. Tune only with a fixture measurement. |
| ISS-043 | Upsert each successful embedding batch; report the persisted count; retry only the remainder. |
| ISS-047 | Add `LLM_MAX_TOKENS` (default 512) and `RAG_CONTEXT_MAX_CHARS` (default 12000); truncate deterministically and document. |
| ISS-050 | A missing snapshot view is a Blocker; an unrecognized shape remains a warning. `doctor`/`check-db` exits 1. |
| ISS-053 | Add a gold/SQLite parity or freshness check with an actionable repair hint. |
| ISS-055 | Resolve required catalogs before the Web host runs; warn or reject an unknown log level. |
| ISS-056 | Add date/size rollover and a bounded overflow action; cap archives. |
| SIM-001 | Remove the dead `v_dated_execution_snapshot`; keep `v_latest_metrics_snapshot`; add an equivalence test or make `AnalyticsQueries.LatestSeries` read the view. Default: remove the dead view and add the equivalence test. |
| SIM-003 / ABS-001 | T3 design first: extract a shared `ObservationRowBuilder` plus entity/parent-link helpers; keep dialect binding in each store; no behavior change; parity green. |
| SIM-004 / ABS-002 | One Core `PipelineExecution` contract for selection, tiers, status, and outcome mapping; each host maps output/errors; parity test. |
| ABS-003 | One `Vocabulary`-backed validator shared by `MetricsCatalog` and `EntitySeed`. |

## Phase 2 queue

Each slice is one cohesive Draft PR. Split a slice further if it exceeds roughly 400 changed
lines or three projects. The `Docs` column lists the minimum files to update in the same PR;
add any other doc the change touches.

### Wave 0 - Preflight (docs-only)

- **0.1 `chore/phase2-preflight`** - update `.kilo/work/PLAN.md`, `.kilo/work/PROGRESS.md`, and
  this plan file to the Phase 2 state; record the fetched `origin/main` SHA and baseline. No
  source changes. Verify: docs-only diff, `git diff --check`.

### Wave 1 - P1 data safety and correctness

- **1.1 `fix/lake-atomicity`** - ISS-001, ISS-005. Temp-file + atomic move for bronze/silver;
  sidecar after the move; quarantine/skip unreadable partitions; injected-failure tests.
  Docs: README lake table, EXPLAINER, DEV_GUIDE medallion, DEPLOY. Verify: Tier 1+2, kill
  mid-write, `lake status`.
- **1.2 `fix/gold-import-integrity`** - ISS-002, ISS-014. Per-metric `COUNT(*)` from the stage
  file; per-table value checksum; staged swap only on match. Docs: EXPLAINER, DEV_GUIDE,
  DEPLOY migration. Verify: Tier 1+2, colliding key and corrupted-value fixtures.
- **1.3 `fix/analytics-order-kind`** - ISS-011, ISS-013. Pass `withSourceKind: true`; append
  deterministic tie-breakers (`entity_code`, `source_kind`, `end_date`, `id`); parity tests.
  Docs: README derived aggregates, EXPLAINER analytics, DEV_GUIDE. Verify: Tier 1, both engines.
- **1.4 `fix/cache-invalidation`** - ISS-012. Clear/abandon `_inflight` or key by generation;
  gated test where the second caller starts after `Invalidate`. Docs: DEV_GUIDE cache. Verify:
  Tier 1.
- **1.5 `fix/transform-finite-membership`** - ISS-015, ISS-021. `double.IsFinite` before and
  after normalization; count skipped rows; fix CPTPP `CL` -> `CHL`; validate membership
  references at load. Docs: README derived aggregates, DATA_SOURCES, EXPLAINER. Verify: Tier
  0+1, CPTPP contains `CHL`.
- **1.6 `fix/dashboard-recovery`** - ISS-034, ISS-035. Backup corrupt layouts; allow an empty
  widget list; suppress autosave until acknowledged; tests plus UI. Docs: DEV_GUIDE builder,
  README pages, DEPLOY backups. Verify: Tier 2 + `verify-ui.sh`.

### Wave 2 - P2/P3 correctness, configuration, CLI, Web, AI

- **2.1 `fix/pipeline-outcomes`** - ISS-004, ISS-006. Per-metric aggregation isolation; per-tier
  outcomes in the summary/logs; injected failure tests. Docs: README run status, EXPLAINER,
  DEPLOY. Verify: Tier 1+2.
- **2.2 `fix/registry-reconcile`** - ISS-003. Delete absent natural keys in the same
  transaction; parity with a rebuilt gold. Docs: EXPLAINER, DEV_GUIDE. Verify: Tier 1+2.
- **2.3 `fix/schema-checkdb`** - ISS-008, ISS-009, ISS-010. Drop fresh vocabulary CHECKs;
  require `schema_version` plus the expected object set in `check-db`; compare constraints,
  defaults, FKs, sequences, and indexes in the parity test. Docs: README schema, DEV_GUIDE,
  DEPLOY check-db sample. Verify: Tier 1+2, version-1 and dropped-view failures.
- **2.4 `fix/config-validation`** - ISS-022, ISS-023, ISS-024, ABS-003. One validator; reject
  duplicate/empty ids, unknown providers, malformed units, duplicate aliases, unresolved
  memberships, invalid aggregation; wire `RAG_RECENT_POINTS`; remove `pipeline_settings`. Docs:
  README/DEV_GUIDE config tables, EXPLAINER, `config/appsettings.example.json`. Verify: Tier 1
  per invalid fixture.
- **2.5 `fix/http-retry`** - ISS-016, ISS-017, SIM-002. Shared fetcher; retry only transient
  statuses/errors; honor `Retry-After`; caller cancellation throws; delete the DBnomics copy.
  Docs: DATA_SOURCES, EXPLAINER, DEV_GUIDE. Verify: Tier 1: 400 once, 500 three times, 429
  waits.
- **2.6 `fix/entity-diagnostics`** - ISS-018, ISS-019, ISS-020. Period/value warning and count;
  curated-name preservation; alias-query failure handling. Docs: EXPLAINER entity resolution,
  DATA_SOURCES, DEV_GUIDE. Verify: Tier 1.
- **2.7 `fix/cli-cancel-args`** - ISS-025, ISS-026, ISS-027, ISS-066. CTS + SIGINT exit 130;
  reject unsupported `--dry-run`; per-command allowlists/values; usage lists every shipped
  command. Docs: README CLI, DEV_GUIDE, DEPLOY exit codes, CHANGELOG. Verify: Tier 2: SIGINT,
  unknown flag/missing value, `extract --dry-run` has no writes.
- **2.8 `refactor/pipeline-contract`** - SIM-004, SIM-005, ABS-002. One Core execution
  contract; CLI errors to stderr; completion line only on success; parity test. Docs:
  EXPLAINER, DEV_GUIDE CLI/Web. Verify: Tier 2.
- **2.9 `fix/web-job-log`** - ISS-028, ISS-029, ISS-051, ISS-054. End the job log tag; dispose
  CTS and cancel/await on shutdown; log HTTP >= 400; include exception detail in the in-memory
  sink. Docs: DEV_GUIDE jobs/logging, DEPLOY. Verify: Tier 1+2.
- **2.10 `fix/api-hardening`** - ISS-030, ISS-031, ISS-032, ISS-033. CSV CR/LF/formula;
  `Location: /api/jobs/current`; `RequestAborted` through reads and CSV rows; register
  `List<CorrelationResult>` and `LogEntry[]` in `ApiJsonContext`. Docs: README API, DEV_GUIDE,
  EXPLAINER. Verify: Tier 1+2.
- **2.11 `fix/diagnostics-logging`** - ISS-050, ISS-052, ISS-053, ISS-055, ISS-056. Missing view
  is a blocker; lake path from `CliPaths.Root()`; gold parity/freshness check; startup catalog
  validation and unknown log level; date/size rollover and bounded overflow. Docs: README
  operations, DEV_GUIDE diagnostics/logging, DEPLOY. Verify: Tier 1+2 on broken scratch stores.
- **2.12 `fix/ui-lifecycle-errors`** - ISS-036, ISS-037, ISS-038, ISS-039, ISS-040, ABS-004.
  Runner disposal/CTS; asset-import retry; per-section errors and retry; shared error banner;
  labels/ARIA/progress values. Docs: DEV_GUIDE Web/builder, README pages. Verify: Tier 2 +
  `verify-ui.sh`.
- **2.13 `fix/ai-cancel-errors`** - ISS-044, ISS-045, ISS-046, ISS-048. Caller cancellation
  propagates; connectivity failures are actionable; dimension mismatch is non-retryable; wrap
  `sqlite-vec` load failures with the resolved path. Docs: DEV_GUIDE chat/vector, README
  troubleshooting. Verify: Tier 1.
- **2.14 `fix/rag-budget`** - ISS-042, ISS-047. Relevance floor; `LLM_MAX_TOKENS` and
  `RAG_CONTEXT_MAX_CHARS`; below-threshold returns `NoContextAnswer` with zero LLM calls;
  bounded payload. Docs: README/DEV_GUIDE config, EXPLAINER RAG. Verify: Tier 1+2.
- **2.15 `fix/vector-persist`** - ISS-043, ISS-049. Per-batch upsert and persisted count;
  assert 768 dimensions before SQL. Docs: EXPLAINER vector, DEV_GUIDE. Verify: Tier 1: second
  batch failure keeps the first.

### Wave 3 - Measured performance

- **3.1 `perf/snapshot-entities`** - OPT-001, OPT-002. Remove the full latest-window
  materialization for unfiltered snapshot; count only the limited entity result set; measure
  cold/warm on the 1M-row fixture. Docs: EXPLAINER analytics, DEV_GUIDE performance. Verify:
  Tier 2 with before/after p50/p95 and plans.
- **3.2 `perf/aggregation-target`** - pre-existing aggregation perf item. Test the composite
  `(metric_id, entity_id)` index and/or CTE tuning on 200/24k and 400/48k; record the result;
  do not claim a win without numbers. Docs: OPTIMIZATIONS tracker, EXPLAINER. Verify: Tier 2.
- **3.3 `perf/vector-measure`** - pre-existing vector perf item. Measure the 1M-observation
  document build; record time and memory; close or defer with the baseline. Docs:
  OPTIMIZATIONS tracker, DEV_GUIDE. Verify: Tier 2.
- **3.4 `test/perf-harness`** - OPT-003. Add cold/cache-busted mode and the missing analytics
  endpoints to `scripts/perf/measure.sh`. Docs: README tests, DEV_GUIDE, docs/CI perf job.
  Verify: Tier 2: cold and warm rows.

### Wave 4 - Tests, scripts, CI

- **4.1 `test/determinism`** - ISS-057, ISS-058, pre-existing test polling item. Inject the
  diagnostics probe timeout/`TimeProvider`; use `TempStore` for Web gold; replace bounded
  polling with gates. Docs: AGENTS tests, DEV_GUIDE tests. Verify: Tier 1, slowest Core test
  under 0.5 s, no `econdata-web-gold-*` leftovers.
- **4.2 `ci/timeouts`** - ISS-059, ISS-060. Add per-job `timeout-minutes`; cache key on the
  Playwright csproj; ephemeral/early-fail perf port; `trap ... EXIT` in `verify.sh --uat`.
  Docs: docs/CI.md, README tests. Verify: read the workflow, `bash -n`, `check-ledger`.

### Wave 5 - Structural simplifications (last)

- **5.1 `refactor/latest-rule`** - SIM-001. Remove the dead view; keep one latest-series rule;
  add the raw/derived tie equivalence test. Docs: EXPLAINER schema/analytics, DEV_GUIDE. Verify:
  Tier 1+2, both engines.
- **5.2 `perf/index-cleanup`** - OPT-004. Drop redundant prefix indexes; update the schema
  parity test; confirm hot-query plans unchanged. Docs: EXPLAINER schema. Verify: Tier 2.
- **5.3 `refactor/http-lifetime`** - OPT-005, OPT-006. `using` the JsonDocuments; handler
  rotation via `IHttpClientFactory` or `PooledConnectionLifetime`. Docs: EXPLAINER Web,
  DEV_GUIDE. Verify: Tier 2.
- **5.4 `refactor/endpoint-split`** - pre-existing Web endpoint split. Move `/api/*` maps to
  `Endpoints/*`; share `StoreAvailable`/`DatabaseUnavailable`; JSON shapes unchanged. Docs:
  EXPLAINER, DEV_GUIDE, AGENTS. Verify: Tier 0+2, API tests unchanged.
- **5.5 `refactor/durability-edge`** - ISS-007. Sweep stale stage files; make
  registration+observations atomic where safe. Docs: EXPLAINER, DEV_GUIDE. Verify: Tier 1+2.
- **5.6 `refactor/dashboard-cas`** - ISS-041. Revision + CAS under the store gate; conflict
  affordance; no stale overwrite. Docs: DEV_GUIDE builder, README. Verify: Tier 2 +
  `verify-ui.sh`.
- **5.7 `refactor/observation-seam`** - SIM-003, ABS-001. T3 design first; shared observation
  builder and entity/parent-link helpers; dialect binding stays in each store; no behavior
  change. Docs: EXPLAINER persistence. Verify: Tier 0+2, parity tests green.

### Wave 6 - Documentation refresh (last)

- **6.1 `docs/drift`** - ISS-061, ISS-062, ISS-063, ISS-064, ISS-065. Fix `auto` readiness
  wording, deployment scale, `weighted`, page inventories, and the merge-only workflow
  contradiction. Verify: Tier 3, links, `DocCommandTests`.
- **6.2 `docs/refresh`** - comprehensive refresh described in Phase 3. This is the final PR;
  it folds `CHANGELOG`'s duplicate `[Unreleased]`, updates every doc and the example config,
  and closes any remaining drift. Verify: full docs protocol.

## Per-slice workflow

1. Branch from `origin/main` (or from the unmerged dependency branch): `fix|perf|refactor|test|docs/<slug>`.
2. Read the tracker entry for every ID; append a fix card to `.kilo/work/PROGRESS.md` with
   acceptance, test plan, verification tier, and current step.
3. **Test first.** Add/extend the failing test. For absence/dry-run/no-op assertions, do the
   Tier 1 mutation proof (break the guard, watch it fail, restore, watch it pass).
4. Implement the minimum production change.
5. Shrink the diff; no drive-by refactors.
6. Verify with the matrix below and update the docs in the same PR.
7. Append the tracker status: `- [YYYY-MM-DD] [DONE] <ID>: <summary>; commit <sha>; PR <url>; evidence: <commands>.`
   Use `[PARTIAL]`, `[DEFERRED]` with a reason, or `[INVALID]` with evidence when needed.
   Trackers are append-only; use the append-only harness, never rewrite prior entries.
8. Add the `CHANGELOG.md` entry for user-facing changes.
9. Commit, push, and open a Draft PR. Use `--base <dependency>` only when stacked; otherwise
   base `main`. After the dependency merges, rebase and retarget with `gh pr edit <n> --base main`.

Stop and split if a slice exceeds roughly 400 changed lines or three projects, or if it needs a
schema migration, a public API change, a new dependency, or a concurrency redesign. Write the
T3 design note and do not guess.

## Verification matrix

| Change type | Required evidence |
|---|---|
| Core / CLI / cross-cutting | `dotnet build EconData.slnx` (0 warnings), targeted Core filter, `dotnet format ... --verify-no-changes`, full suite before PR |
| Web API / services | Build, targeted Web filter, format, full suite before PR |
| Blazor UI / JS | Above plus `bash scripts/verify-ui.sh` |
| Schema / data path | Above plus `check-db` on a scratch `--db-path`, `lake status`, `doctor` on a scratch lake, parity filters |
| Analytics / lake | Both-engine parity filters (SQLite + DuckDB) |
| Performance | `scripts/perf/seed.py` + `scripts/perf/measure.sh` before/after on the same fixture; record p50/p95 and plans |
| Absence / dry-run / no-op | Tier 1 mutation proof |
| Docs | Tier 3: run every documented command once or cite the test; link check; no stale counts |

Coverage stays at 100% lines/branches. If a fix adds reachable code, add tests. Do not add
exclusions to pass `verify.sh --enforce-coverage`.

## Phase 3 - Documentation refresh

### 3.1 Per-fix rule

Every PR updates the docs it changes. Do not leave a doc claim for the final PR if the behavior
changed in this slice. User-facing changes also get a `CHANGELOG.md` entry under `[Unreleased]`.

### 3.2 Final refresh deliverables

| File | Required changes | Verification |
|---|---|---|
| `README.md` | Current metric/feature counts; CLI list; lake refresh table; `auto` = ready (schema + >=1 observation); Web pages add `/chat`; API table add `/api/chat`; env table add new keys; doc-system table add `OPTIMIZATIONS`/`SIMPLIFICATIONS`/`ABSTRACTIONS`; "Commit & Draft PR" and work-branch wording; remove stale counts. | Tier 3: run command samples, `DocCommandTests`, link check, `grep` env keys. |
| `EXPLAINER.md` | Solution layout (`Endpoints/`, `tests/Shared`); UPSERT strategy (atomic temp+move, per-metric counts, reconciliation); transform (finite checks, retries, period warnings); `auto` readiness; analytics source-kind/tie order/snapshot; RAG relevance floor/token budget/batch upsert; schema v2; remove `weighted`. | Tier 3; `grep` symbols; run samples. |
| `docs/DEV_GUIDE.md` | Page inventory add `/chat` and `/lake`; Web DI/services (endpoint modules, JobService CTS/shutdown, log-sink tag); builder corrupt backup/empty layout/CAS/retry; config table add new keys and remove no-ops; logging rotation/bounds; CLI cancellation/exit codes; `check-db`/`doctor`; CSV/JSON/`RequestAborted`; AI/vector errors; tests. | Tier 3; UI claims via `verify-ui.sh`. |
| `docs/CI.md` | Job timeouts; csproj cache key; required checks + perf job; Playwright gating; no stale claims. | Read `ci.yml`; `bash -n`; `check-ledger`. |
| `docs/DEPLOY.md` | Current scale by reference to `config/metrics.json` (46 metrics); `check-db` sample with `schema_version`; exit codes 1/2/130; migration/rollback; import checksum; log rotation; updated troubleshooting. | Run `check-db`/`doctor`/`lake status`; Tier 3. |
| `docs/DATA_SOURCES.md` | Verify provider/series counts; retry/`Retry-After`, finite filtering, period/value warnings, entity validation; keyed-source behavior. | Cross-check `config/metrics.json`; provider tests. |
| `AGENTS.md` | Architecture facts for atomic tier writes, endpoint modules, config validation, source-kind/tie order, RAG config, diagnostics; commands/quality checks; keep it concise. | `dotnet build`; run documented commands; no stale paths. |
| `.kilo/WORKFLOW.md` | Only process changes: main-based fix PRs after an audit merge, structural-last rule, docs refresh phase. Leave stable sections unchanged. | Read; no contradiction with `AGENTS.md`. |
| `CHANGELOG.md` | One `[Unreleased]`; fold the duplicate historical block; add every user-facing Phase 2 change under Added/Changed/Fixed/Removed; docs refresh entry. | `grep -n "Unreleased"` = 1; entries match PRs. |
| `config/appsettings.example.json` | Add `RAG_MIN_SIMILARITY`, `LLM_MAX_TOKENS`, `RAG_CONTEXT_MAX_CHARS`, and the log-rotation keys; remove `pipeline_settings`; every key consumed. | Config tests; `grep` each key in `src/`; README/DEV_GUIDE tables match. |

### 3.3 Documentation verification protocol

1. Extend `DocCommandTests.Docs` to include `docs/CI.md`, `docs/DATA_SOURCES.md`, and
   `.kilo/WORKFLOW.md`; extend the command/flag guard for new flags and exit-code examples.
2. Cross-check every `config/appsettings.example.json` key against `src/` and the README/
   DEV_GUIDE tables with `grep -R`; no documented no-ops.
3. Run each documented CLI command in `/tmp/kilo/phase2-docs`; record exit codes and the
   user-visible line. Do not run live network extraction; use `--dry-run`, `check-db`,
   `doctor`, `lake status`, `backup`, and `--help`.
4. Compare the page inventory to `grep -R "@page"` and the API table to
   `grep "Map(Get|Post|Put|Delete)"`.
5. Check relative links with a one-off Python script in `/tmp`; no dead links.
6. Run `git diff --check`, `dotnet format ... --verify-no-changes` if code changed,
   `bash scripts/verify.sh --enforce-coverage`, `bash scripts/check-ledger.sh`, and
   `bash scripts/verify-ui.sh` when a UI claim changed.
7. The final docs PR body carries the observed ledger rows; no claim without output.

## Phase 2/3 exit criteria

- All 81 audit findings and the 4 pre-existing items are `[DONE]`, `[DEFERRED]` with a reason,
  or `[INVALID]` with evidence. No orphan IDs or contradictory cross-references.
- All P1/P2 items fixed. P3/P4 fixed or deferred; structural slices merged or explicitly
  deferred after parity proof.
- Every PR has green required checks; coverage remains 100% lines/branches.
- Docs are accurate, commands were run, links resolve, one `[Unreleased]`, and no stale counts.
- Final full run: `verify.sh --enforce-coverage`, `verify-ui.sh` (if UI touched),
  `check-ledger.sh`, `dotnet format ... --verify-no-changes`, and `git status --short` clean.
- No repo `output/`/`logs/` writes from tests; no `TODO`/`FIXME` left behind.
- `.kilo/work/PROGRESS.md` holds the final summary: slices, IDs, PR URLs, tier split, observed
  commands, and un-runnable checks.

## Verification ledger

| Deliverable | Command | Expected | Observed |
|---|---|---|---|
| Preflight main | `git ls-remote origin main` | `e692547...` or descendant | `e6925471432f6dbe642a3b463039e58c0951e22a` (2026-11-30) |
| Trackers present | `git ls-tree --name-only origin/main .kilo/work/` | Six tracker files | ABSTRACTIONS, ISSUES, OPTIMIZATIONS, PLAN, PROGRESS, SIMPLIFICATIONS |
| Queue covers backlog | Compare queue IDs with tracker IDs | 66 ISS + 6 OPT + 5 SIM + 4 ABS + 4 existing | Counts observed: 66/6/5/4 = 81 + 4 existing |
| Wave 1 green | Per-PR checks | P1 slices merged with evidence | TODO |
| Wave 2 green | Per-PR checks | P2/P3 slices merged with evidence | TODO |
| Wave 3 measured | `seed.py` + `measure.sh` | Before/after p50/p95 recorded | TODO |
| Wave 4 green | `verify.sh`, `check-ledger.sh` | Tests/CI/timeout slices green | TODO |
| Wave 5 parity | Parity filters + UI suite | Structural slices green or deferred | TODO |
| Docs drift | `DocCommandTests`, link check | ISS-061..065 fixed | TODO |
| Docs refresh | Full docs protocol | All files accurate; one Unreleased | TODO |
| Coverage | `bash scripts/verify.sh --enforce-coverage` | 100% lines/branches, `verify: ok` | TODO |
| Browser | `bash scripts/verify-ui.sh` | 3/3 when UI touched | TODO |
| Program complete | Exit criteria | Trackers reconciled; tree clean | TODO |

## Target files

| Path | Change |
|---|---|
| `.kilo/work/ISSUES.md` | Append status/evidence for every `ISS-*` item. |
| `.kilo/work/OPTIMIZATIONS.md` | Append status and measured before/after for `OPT-*` and existing perf items. |
| `.kilo/work/SIMPLIFICATIONS.md` | Append status for `SIM-*` and the endpoint split. |
| `.kilo/work/ABSTRACTIONS.md` | Append status for `ABS-*` and the endpoint split. |
| `.kilo/work/PLAN.md` | Active Phase 2 summary; archive when done. |
| `.kilo/work/PROGRESS.md` | Preflight, fix cards, evidence, final summary. |
| `.kilo/plans/1796001351631-repo-wide-tracker-audit-and-fix-program.md` | This plan; update on the preflight branch. |
| `README.md`, `EXPLAINER.md`, `docs/DEV_GUIDE.md`, `docs/CI.md`, `docs/DEPLOY.md`, `docs/DATA_SOURCES.md`, `AGENTS.md`, `.kilo/WORKFLOW.md`, `CHANGELOG.md`, `config/appsettings.example.json` | Per-fix updates and the final refresh. |
| Source, SQL, config, tests, scripts | Per finding; no files pre-committed by this plan. |

## Out of scope

- New data sources/providers, new UI frameworks, JS toolchains, or bundlers.
- P2-14 chat token streaming and P2-15 tree-shaken ECharts (remain deferred).
- Bronze/silver re-architecture or `sqlite-vec` rebuild/replacement.
- Coverage target changes; 100% stays.
- Committing to `main` or merging PRs; the user reviews and merges.
- Cosmetic naming/formatting churn with no behavioral, duplication, or testability payoff.
- Re-auditing the repo; the Phase 1 findings are the backlog.

## Risks and stop rules

- **Local checkout is stale.** Fetch and branch from `origin/main`; never build the Phase 2 plan
  on `72b5e52`.
- **A P0 data-loss/security issue appears mid-slice.** Record it immediately; it jumps the
  queue, but do not fold it into an unrelated PR.
- **A fix needs schema/public-API/concurrency design.** Stop, write a short T3 note, and split
  the slice.
- **A finding is invalid or already fixed.** Append `[INVALID]` with evidence; never delete it.
- **Coverage would drop.** Add tests; do not add exclusions or skip checks.
- **A docs claim is unverified.** Do not document it until the Tier 2 command has been run.
- **Tracker conflicts.** Rebase and keep both appended bullets; never rewrite earlier entries.
- **Scope creep in a slice.** Stop at the listed IDs; new observations go to the trackers.

## Open questions

None. The decision register above is the plan of record; only a contradiction found during
implementation reopens a decision.
