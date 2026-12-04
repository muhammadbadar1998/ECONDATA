# AGENTS.md

EconData is a Go + HTMX pipeline that pulls macroeconomic indicators from DBnomics,
FRED, and EIA, resolves entities and units, and loads them idempotently into a local
SQLite serving database, with an optional bronze -> silver Parquet staging lake. It
includes a tool-first chat layer (fixed, parameterized queries) with a vector-backed
RAG path (sqlite-vec), analytics APIs, a CLI, and a localhost server-rendered dashboard.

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
| `cmd/econdata/` | CLI entry point (`init-db`, `check-db`, `backup`, `doctor`, `extract`, `lake`, `vectorize`, `chat`). |
| `cmd/econdata-web/` | Web entry point: JSON API, `html/template` pages, HTMX fragments, graceful shutdown. |
| `internal/config/` | Env/file config, catalog/entity seed loading, path resolution, vocabulary validation. |
| `internal/store/` | SQLite factory (read-write/read-only pragmas), schema init/verify/migration, bulk upsert, loader, `:memory:` support. |
| `internal/extract/` | DBnomics/FRED/EIA providers, retry policy, paging, composite routing. |
| `internal/transform/`, `internal/entities/` | Period parsing, safe unit normalization, alias/ISO3/unknown entity resolution. |
| `internal/aggregation/` | Derived sum/mean rows with the half-coverage rule. |
| `internal/pipeline/` | Extract → transform → load runner, selection, bronze/silver tiers. |
| `internal/lake/` | Bronze/silver Parquet staging (pinned `parquet-go`), `.count` sidecars. |
| `internal/analytics/` | Read queries, growth/ranking/correlation/freshness, lake status. |
| `internal/ai/` | Ollama embedder (768-dim) and OpenAI-compatible chat client with retries. |
| `internal/catalog/` | vec0 store, document formatting/hashing, coverage reader, vectorizer. |
| `internal/chat/` | Intent classification, six fixed tools, validator, RAG answerer, orchestrator. |
| `internal/jobs/` | Single-job service, progress/steps, in-memory log sink, pipeline executor. |
| `internal/dashboard/` | Layout validation/messages, defaults, revision/CAS, corrupt-file quarantine. |
| `internal/web/`, `web/templates/`, `web/static/` | Page handlers, templates, HTMX 2.0.8, `builder.js`, vendored assets. |
| `internal/webread/`, `internal/cache/` | 30s single-flight read-through cache with generation invalidation. |
| `internal/logging/` | Rotating file sinks (`logs/econdata.txt`, dated/latest files) + console split. |
| `web/tests/`, `scripts/verify-go-ui.sh` | Playwright 1.65.1 browser smoke tests. |
| `testdata/fixture.sql`, `testdata/goldens/` | Deterministic DB fixture and captured JSON/CSV goldens. |
| `config/metrics.json` | Metric catalog. Adding a metric must not require a code change. |
| `config/entities.json` | Canonical entities, aliases, memberships. |
| `sql/sqlite/schema.sql` | SQLite DDL + views. The vec0 table is created at runtime. |
| `output/` | `econdata.db`, `lake/`, logs, dashboards — gitignored. Never commit it. |

Read [`docs/GO_MIGRATION.md`](./docs/GO_MIGRATION.md) for module-level architecture and
[`docs/CUTOVER.md`](./docs/CUTOVER.md) for the completed cutover checklist.

## Build and Dev

- **Go**: 1.26+ (pure Go, no CGO).
- **Build**: `go build ./...`
- **Verify**: `bash scripts/verify-go.sh` (gofmt + go vet + `go test -race ./...` + build)
- **Test**: `go test ./...`; single test `go test ./internal/<pkg> -run TestName -v`
- **Format**: `gofmt -w cmd internal` (CI checks `gofmt -l`)
- **Init schema**: `go run ./cmd/econdata init-db --db-path ./output/econdata.db`
- **Check schema**: `go run ./cmd/econdata check-db --db-path ./output/econdata.db`
- **Pipeline**: `go run ./cmd/econdata extract --metrics all --db`
- **Lake**: `go run ./cmd/econdata lake status`
- **Web UI**: `go run ./cmd/econdata-web` → `http://127.0.0.1:5000`
- **Vectorize / chat**: require Ollama (`ollama serve`, `nomic-embed-text`); not needed for the test suite.
- **Hermetic tests**: use `t.TempDir()`, `t.Setenv("OUTPUT_DIR"/"ECONDATA_LAKE_DIR"/"ECONDATA_LOG_DIR")`, and `testdata/fixture.sql`; never write repo `output/` or `logs/`.
- **SQLite driver**: `modernc.org/sqlite` + blank-import `modernc.org/sqlite/vec` (v0.1.9 embedded). Do not add CGO or `RegisterPageCache`.
- **Schema changes**: `dbe_schema_meta.schema_version` gates migrations; v1 → v2 backs up to `<db>.pre-v2.bak` and rebuilds vocabularies without CHECKs in a transaction. Validate closed vocabularies in `internal/config`, not in DDL.
- **Analytics semantics**: derived aggregate rows are part of growth/ranking/correlation; ranking excludes aggregates/placeholders, freshness is raw-only, and the latest snapshot prefers raw on a tie.
- **Web pages**: call `ReadModel`/analytics/chat in-process; no page self-calls to `/api/*`.

## Quality Checks

| Area | Checks |
|---|---|
| All | `bash scripts/verify-go.sh` |
| Golden/API parity | `go test ./internal/api -run TestGoldens` |
| Web pages/HTMX | `go test ./internal/web` |
| CLI | `go test ./internal/cli` |
| Browser | `bash scripts/verify-go-ui.sh` (Playwright 1.65.1) |
| Coverage | `go test -count=1 -coverpkg=./internal/... -coverprofile=output/coverage/go.out ./internal/...` then `python3 scripts/coverage-go.py` |
| Schema/lake | `go run ./cmd/econdata check-db --db-path <scratch>` and `lake status` against a scratch `ECONDATA_LAKE_DIR` |

CI (`.github/workflows/ci.yml`) runs three required checks: `build & test (coverage)`
(`scripts/verify-go.sh` + the coverage gate), `verification ledger`
(`scripts/check-ledger.sh`), and `browser tests (playwright)` (`scripts/verify-go-ui.sh`).
Merges to `main` are blocked until all three are green. The coverage gate is currently a
**ratchet** (64% floor; 65% measured) because the Go port has not reached the former 100% contract; raise it
in `docs/CUTOVER.md`/CI as coverage improves.

If a check cannot run (for example no Ollama), state exactly which check was not run —
never claim green without running it.

## Verification Protocol

Evidence is a command you ran and the output it produced — not "the tests pass", not the
plan says so. Apply only the tier that matches the change.

| Tier | Applies to | Required |
|---|---|---|
| 0 | Every change | `bash scripts/verify-go.sh`, the targeted test, `gofmt -l cmd internal`, `git status --short` |
| 1 | Any new or changed test | Prove it can fail: break the production guard, watch it fail, restore, watch it pass. Required for tests asserting an absence |
| 2 | Observable behavior: CLI command/flag, API endpoint, lake/file output, exit code | Run it end-to-end in a scratch dir; check exit code, user-visible line, and side-effect state |
| 3 | Documentation claims | Every documented command has been run once or is covered by a test |
| 4 | Before declaring an item or plan done | The ledger cell holds observed output; no `TODO` remains; the tree is clean; un-runnable checks are named |

Mutation check (restore afterwards and confirm `git diff` is empty):

```bash
cp internal/<pkg>/<file>.go /tmp/kilo/<file>.go.bak
# reintroduce the exact bug the test claims to catch
go test ./internal/<pkg> -run <TestName>   # must FAIL
cp /tmp/kilo/<file>.go.bak internal/<pkg>/<file>.go
go test ./internal/<pkg> -run <TestName>   # must PASS
```
