# AGENTS.md

EconData is a C# 15 / .NET 11 pipeline that pulls macroeconomic indicators from DBnomics,
resolves entities and units, and loads them idempotently into a local SQLite database
and/or a DuckDB gold tier through an optional bronze -> silver -> gold lake. It includes a
tool-first chat layer (fixed, parameterized queries) with a vector-backed RAG path,
analytics APIs, a CLI, and a localhost Blazor dashboard.

- ALWAYS USE PARALLEL TOOLS WHEN APPLICABLE.
- The default branch in this repo is `main` and it is **merge-only**.
- **Never push or commit directly to `main`.** Create a `type/slug` branch, push it, and
  open a **Draft PR** (`gh pr create --draft`); the user reviews and merges. The only
  exception is an explicit user instruction to push to `main` for that specific change.
- Prefer automation: execute requested actions without confirmation unless blocked by missing info or safety/irreversibility.
- You may be running in a git worktree. All changes must be made in your current working directory — never modify files in the main repo checkout.
- **Low-noise output**: keep chat narration minimal. Do not narrate individual file reads, grep searches, or routine tool calls; output only a concise plan before editing, blockers if any, and the final verification commands/output.
- **Single vertical slice**: scope each task to one cohesive, testable vertical slice before starting another.
- **Workflow**: read [`.kilo/WORKFLOW.md`](./.kilo/WORKFLOW.md) before planning any change. It defines the six-phase loop (plan -> test first -> implement -> shrink -> verify -> commit & Draft PR), model tier discipline, prompt caching, and the persistent working documents in `.kilo/work/`.

## Architecture Facts

| Path | Purpose |
|---|---|
| `src/EconData.Core/` | Class library: ETL, SQLite, DuckDB lake tiers, analytics, vector catalog, chat orchestration, pipeline runner. All domain logic lives here. |
| `src/EconData.Core/Lake/` | Bronze/silver Parquet tiers and DuckDB gold (`GoldTier`), lake paths and schema bootstrap. |
| `src/EconData.Cli/` | Console entry point (`Program.cs` command dispatch, `Cli/PipelineRunner`). |
| `src/EconData.Web/` | Blazor Server UI + Minimal API. Localhost only, single user, one pipeline job at a time. |
| `tests/EconData.Tests/` | xUnit tests for Core (hermetic temporary SQLite and DuckDB, real `sqlite-vec` extension). |
| `tests/EconData.Web.Tests/` | Web API, job, and builder tests. |
| `config/metrics.json` | Metric catalog. Adding a metric must not require a code change. |
| `config/entities.json` | Canonical entities, aliases, memberships. |
| `sql/sqlite/schema.sql` | SQLite DDL + views (structured store and legacy path). |
| `sql/duckdb/schema.sql` | DuckDB gold DDL + views: sequence-backed ids, fully qualified columns. |
| `native/sqlite-vec/<rid>/` | Vendored `sqlite-vec` loadable extension (v0.1.9). Do not rebuild or replace it. |
| `output/` | `econdata.db`, `lake/` (bronze/silver/gold), logs, dashboards — gitignored. Never commit it. |

Read [`EXPLAINER.md`](./EXPLAINER.md) for module-level architecture and
[`docs/DEV_GUIDE.md`](./docs/DEV_GUIDE.md) before touching Web services, the builder, or
configuration plumbing.

## Build and Dev

- **SDK**: .NET SDK **11.0.1xx** is pinned by `global.json` (`11.0.100`, `rollForward: latestFeature`). Do not change the pin to make a build work; install the SDK instead.
- **Build**: `dotnet build EconData.slnx`
- **Test**: `dotnet test EconData.slnx` (all suites); add `--logger trx` and inspect with `python3 scripts/test-timing.py <dir>` for slow tests
- **Single test**: `dotnet test EconData.slnx --filter "FullyQualifiedName~ClassName"`
- **Format**: `dotnet format EconData.slnx --verify-no-changes` (CI-style check); drop `--verify-no-changes` to apply.
- **Init schema**: `dotnet run --project src/EconData.Cli -- init-db`
- **Check schema**: `dotnet run --project src/EconData.Cli -- check-db`
- **Pipeline**: `dotnet run --project src/EconData.Cli -- extract --metrics all --db`
- **Lake**: `lake init` (gold schema), `lake status`, `lake build-gold`, `lake rebuild` (rebuild-and-swap), `lake import-from-sqlite` (one-way backfill)
- **Web UI**: `dotnet run --project src/EconData.Web` -> `http://127.0.0.1:5000`
- **Vectorize / chat**: require a running Ollama (`ollama serve`, `nomic-embed-text`); they are not needed for the test suite.
- **Hermetic tests**: use `tests/Shared/` (`FakeSource`, `StubEmbedder`, `StubChatModel`, `StubHttpHandler`, `TempStore`, `SeededPipeline`); never delete WAL files or clear global SQLite pools. Tests must not write repo `output/` or `logs/` (`TestEnvironment` redirects those to a temp root).
- **Schema changes**: `dbe_schema_meta.schema_version` gates migrations; v1 → v2 backs up to `<db>.pre-v2.bak`, rebuilds vocabularies without CHECKs in a transaction, and is a no-op after. Validate closed vocabularies in `Configuration/Vocabulary.cs`, not in DDL.
- **Analytics semantics**: derived aggregate rows are part of growth/ranking/correlation; ranking excludes aggregates/placeholders, freshness is raw-only, and the latest snapshot prefers raw on a tie. Keep SQLite and DuckDB parity tests green.
- **Web pages**: call `WebDataClient`/`ChatAnswerService`/`WebReadModel` in-process; no page `HttpClient`, loopback policy, or self-calls to `/api/*`.

## Quality Checks

Before saying an implementation is ready, run the smallest relevant checks for everything you touched. `TreatWarningsAsErrors` and `EnforceCodeStyleInBuild` are on, so warnings are build failures — do not suppress them to get green.

| Area | Checks |
|---|---|
| Core / CLI / cross-cutting | `dotnet build EconData.slnx`, `dotnet test EconData.slnx --filter "FullyQualifiedName~EconData.Tests"` |
| Web | `dotnet build EconData.slnx`, `dotnet test EconData.slnx --filter "FullyQualifiedName~EconData.Web.Tests"` |
| Web UI (browser) | `bash scripts/verify-ui.sh` (installs Chromium, sets `ECONDATA_UI_TESTS=1`; skipped by the default `dotnet test`, but **required in CI**) |
| Formatting | `dotnet format EconData.slnx --verify-no-changes` |
| Schema or data-path change | `dotnet run --project src/EconData.Cli -- check-db` against a scratch `--db-path`; for gold, `lake status` and `doctor` against a scratch `ECONDATA_LAKE_DIR` |
| Analytics or lake change | Tests must cover **both** SQLite and DuckDB (engine parity), e.g. `--filter "FullyQualifiedName~GoldAnalytics|FullyQualifiedName~LakeTier"` |

CI (`.github/workflows/ci.yml`) runs the full suite on every PR as three required
checks: `build & test (coverage)` (`scripts/verify.sh --enforce-coverage` plus coverage
artifact/summary), `verification ledger` (`scripts/check-ledger.sh`), and
`browser tests (playwright)` (`scripts/verify-ui.sh`). Merges to `main` are blocked until
all three are green; run `gh pr checks <n>` before reporting a PR ready.

If a check cannot run (for example no .NET SDK or no Ollama in the environment), state exactly which check was not run — never claim green without running it.

## Verification Protocol

Evidence is a command you ran and the output it produced — not "the tests pass", not "the
plan says so". Apply only the tier that matches the change; the tiers exist to stop false
claims, not to add ritual.

| Tier | Applies to | Required |
|---|---|---|
| 0 | Every change | `dotnet build EconData.slnx` (0 warnings), the targeted test filter, `dotnet format EconData.slnx --verify-no-changes`, `git status --short` |
| 1 | Any new or changed test | Prove it can fail: break the production guard, watch it fail, restore, watch it pass. **Required** for tests asserting an absence (dry-run, no-op, "does not throw") |
| 2 | Observable behavior: CLI command/flag, API endpoint, lake/file output, exit code | Run it end-to-end in a scratch dir; check the exit code, the user-visible line, and the side-effect state |
| 3 | Documentation claims | Every documented command has been run once or is covered by a test; do not document behavior before its Tier 2 check passes |
| 4 | Before declaring an item or plan done | The ledger cell holds observed output; no `TODO` remains; the tree is clean; un-runnable checks are named, never "green" |

Mutation check (proves a test is load-bearing; restore afterwards and confirm `git diff` is empty):

```bash
cp src/<file>.cs /tmp/kilo/<file>.cs.bak
# reintroduce the exact bug the test claims to catch
dotnet test EconData.slnx --filter "FullyQualifiedName~<TestClass>"   # must FAIL
cp /tmp/kilo/<file>.cs.bak src/<file>.cs
dotnet test EconData.slnx --filter "FullyQualifiedName~<TestClass>"   # must PASS
