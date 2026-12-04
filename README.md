# EconData

A **Go + HTMX** pipeline for macroeconomic data: it pulls indicators from
[DBnomics](https://db.nomics.world/), FRED, and EIA, resolves entities and units, and
loads them idempotently into a **local SQLite** serving database, with an optional
bronze → silver Parquet staging lake. On top of that it provides a **tool-calling chat
layer** for exact data questions, a vector-backed RAG path for explanatory questions,
analytics endpoints, a CLI, and a localhost server-rendered dashboard with a pipeline
runner.

No database server, Docker, or credentials are required — everything lives under
`output/`: SQLite is the single structured store and holds the vector index.
`modernc.org/sqlite` + `modernc.org/sqlite/vec` embed sqlite-vec v0.1.9, so there is no
CGO or native extension to install.

## Features

- **ETL**: 46 metrics — 24 historical (World Bank WDI), 2 forecast (World Bank GEP,
  OECD), 2 IMF commodity price sets (PCPS prices and indices for ~110 commodities),
  7 Eurostat oil-stock inventories, 5 FRED daily benchmarks, and 6 EIA weekly
  inventories. The country metrics cover ~265 economies and aggregates. Typed dates,
  unit normalization, and bulk UPSERTs throughout; non-finite values (NaN,
  `Infinity`/`-Infinity`, or overflow before/after normalization) are skipped and counted.
- **Parquet staging lake** (optional): append-only **bronze** Parquet and typed
  **silver** partitions. SQLite remains the serving store.
- **Chat (tool-first)**: an intent classifier routes objective questions — values,
  latest/earliest, comparisons, rankings, catalog lists — to six fixed, parameterized
  tool calls over SQLite. Explanatory questions use a vector RAG path instead.
  Every answer reports the tool calls it made (name, arguments, rows/status) or the
  document keys used.
- **Vector catalog (RAG)**: embeds metric/entity/series summaries into `sqlite-vec`
  (768-dim cosine) for explanatory questions.
- **Analytics API**: growth (YoY/CAGR), rankings, correlations, and data freshness.
- **CLI**: `init-db`, `check-db`, `backup`, `doctor`, `extract`, `lake`, `vectorize`,
  `chat`.
- **Web UI**: server-rendered Go templates + HTMX. Overview, Runner with polling
  progress/logs/cancel, Data, Metrics, Entities, Lake, Runs, Chat, and a drag/resize
  dashboard builder (ECharts + GridStack).
- **Hermetic tests**: temporary SQLite databases, a checked-in fixture/golden set, real
  `sqlite-vec` kNN, and Playwright browser smoke tests.

### How chat retrieves data

`chat.Orchestrator` classifies the question first, then takes one of two paths:

| Question | Path | Source of truth |
| :--- | :--- | :--- |
| Values, latest/earliest, comparisons, rankings, catalog lists | **Tool calls** | SQLite analytics |
| Definitions, explanations, "why"/"how" questions | **RAG** | Embedded metric/entity/series documents |

- **Tool calls are the primary retrieval path for data.** There are six fixed tools —
  `get_series`, `get_latest`, `compare_entities`, `rank_entities`, `list_metrics`,
  `list_entities` — each a parameterized query with validated arguments. The model may
  call up to three in sequence. There is no raw SQL and no text-to-SQL; tool failures
  are returned to the model as text rather than surfaced as a guessed answer.
- **RAG is the secondary path**, used when the question needs prose rather than a
  lookup. It embeds the question, retrieves top-k documents from `sqlite-vec`, and
  answers from those documents, citing the `doc_key`s used.
- **Tool-call reporting.** Every objective answer carries a `toolCalls` list — tool name,
  validated arguments, `ok`/`invalid`/`failed`, row count, and error. `POST /api/chat`
  returns it and the CLI exposes `--show-tools` plus a REPL `tools` command.
- If intent classification fails, the question falls back to RAG rather than guessing
  a tool.

## How this was built (AI-first)

This project was developed AI-first: planning, implementation, verification, and
issue tracking were driven by an orchestrated set of AI agents rather than one long
chat session. The defining trait is not that models wrote the code — it is that the
work was **written down, scoped, and verified** at every step.

### The document system

Several small, purpose-built files are kept in the repo instead of one growing
transcript. Each has a single job and is updated at a specific point in the loop:

| File | Holds | Updated |
| :--- | :--- | :--- |
| `AGENTS.md` | Repository facts: layout, commands, invariants, conventions, quality gates | When repo reality changes |
| `.kilo/WORKFLOW.md` | The process itself: tiers, plan requirements, six phases, Definition of Done | Rarely — it governs every change |
| `.kilo/plans/<id>-<phase>.md` | One file per approved plan (see below) | Step 0; amended on approved scope changes |
| `.kilo/work/PLAN.md` | The active plan, in one screen: scope, sequence, open questions | Step 0; archived when the plan ships |
| `.kilo/work/PROGRESS.md` | Phase, checklist, current step, next action, exact gate results | Every step boundary |
| `.kilo/work/ISSUES.md` | Open blockers, known bugs, non-blocking follow-ups, resolved items with test citations | When an issue appears or closes |
| `CHANGELOG.md` | User-facing changes | Before each commit that changes behaviour |
| `docs/DEV_GUIDE.md`, `docs/DEPLOY.md` | Architecture detail and the operations runbook | With the feature they describe |

Rules that make the system work:

- **Write before acting.** The next step is recorded in `PROGRESS.md` before code is
  edited, so a session cut at any point is recoverable.
- **Append, don't rewrite.** Working documents are amended at the bottom; rewriting
  the top invalidates the agent's cached context.
- **One active plan per worktree.** Parallel work gets a separate worktree with its
  own `.kilo/work/` state.
- **Archive on completion.** A shipped plan is summarised under "Done" and
  `PROGRESS.md` is reset for the next task.
- **Resume from the documents, not the repo.** A new session reads `PROGRESS.md`,
  then `ISSUES.md`, then only the files named by the current step — no re-reading the
  whole codebase.

### Deliverables defined before any code

Every plan must contain, and cannot start without:

1. **Numbered deliverables**, each with an explicit *"done when"* criterion.
2. A **target-files table** (`path` → change) so the blast radius is known up front.
3. A **Definition of Done** checklist (build, tests, format, UAT, docs, push).
4. **Executable UAT** — commands to run and the UI states to check.
5. A **tier** and the escalation trigger.
6. Explicit **out-of-scope** items and **open questions**.

Planning pauses for approval. That single gate is what kept scope from drifting: if
something was not a deliverable, it did not get built, and anything found mid-flight
was written into `ISSUES.md` rather than silently absorbed.

### Tiered model orchestration

Capability is matched to task complexity, and escalation happens on evidence — a
second failed attempt at the same problem — not on vibes:

| Tier | Used for | Cost discipline |
| :--- | :--- | :--- |
| **T1 — Mechanical** | Scaffolding, docs, renames, formatting, config entries, fixtures | Default; never escalate for speed |
| **T2 — Standard** | Features to an approved plan, tests, UI wiring, known-cause fixes | Session default |
| **T3 — Deep** | Schema design, SQLite/`sqlite-vec` integration, concurrency, failures without a repro | Brief and deliberate; hand the design back to T2 to execute |

T3 is for **decisions, not typing**. Agent routing follows the same split (`code` =
T2, `debug` = T3, `explore` = T1), and verification is never downgraded because an
edit was "mechanical".

### The six-phase loop

1. **Plan** — deliverables, architecture, test strategy, target files, DoD, UAT;
   pause for approval.
2. **Test first** — write the failing test and confirm it fails for the right reason,
   recording that in `PROGRESS.md`.
3. **Implement** — the minimum production code that makes the tests pass.
4. **Shrink** — re-read the full diff, delete dead code and speculative options, then
   re-run the tests.
5. **Verify** — run the smallest relevant build/test/format/UAT checks for every
   touched project; fix root causes rather than weakening tests or suppressing warnings.
6. **Commit & Draft PR** — conventional commit, changelog entry, push a `type/slug`
   branch, open a Draft PR, then summarise what changed, the UAT results, the tier used,
   and the commit SHA.

Each workstream lands in reviewable commits that are independently green: any commit
on a work branch builds, tests, and formats cleanly on its own.

### Context discipline

Long multi-agent sessions only stay coherent if the context is managed deliberately:

- Stable context (instructions, plan, conventions) goes first; files and symbols are
  referenced by path instead of re-pasted, and only what changed is re-read.
- Working documents are **appended** to rather than rewritten, so the cached prefix
  stays valid and cheap.
- A fresh session is started when the phase or tier changes — the documents, not the
  transcript, carry the state forward.

### Verification is adversarial

Reports are not taken at face value — including an agent's own summary. Claims are
re-checked with independent builds and test runs, and new tests are **mutation
tested**: the implementation is deliberately broken to prove the test fails.

| What was caught | How it was caught |
| :--- | :--- |
| `strftime` on VARCHAR dates and a duplicated bound parameter broke analytics | Query tests over real typed SQLite dates |
| A removed gold command lingered in docs | A doc-drift test that fails when a documented command does not exist |
| `doctor` skipped the lake check when SQLite was absent | An acceptance test for the lake-only deployment |
| Pre-render 500s on Lake/Overview | Page-render tests in the Web suite |
| Parquet API mismatches | A throwaway probe program before any production code |
| Format drift (35 whitespace errors) | Re-running the gate instead of trusting the prior report |
| Lake-status "parity" test that never called the API | Mutation: breaking the endpoint and watching the test still pass |

A bug found this way always ships with a regression test in the same change. A flaky
test is treated as a defect and recorded, not re-run until green.

### Handoff and resumability

Because state lives in committed files, work moves cleanly between models and
sessions: a planner writes the plan, a code agent executes the next deliverable, a
debug agent verifies it, and any of them can stop mid-task without losing context.
The repo — not the conversation — is the source of truth.

The canonical specification of this process lives in
[`.kilo/WORKFLOW.md`](.kilo/WORKFLOW.md), with the active plan summary in
[`.kilo/work/PLAN.md`](.kilo/work/PLAN.md).

The initial build — planning, implementation, tests, and documentation — cost
**under $4** for **207.5M tokens** across **2,401 requests**.

## Requirements

- **Go 1.26+** (pure Go; no CGO).
- **Ollama** (only for `vectorize` and `chat`):
  ```bash
  ollama serve
  ollama pull nomic-embed-text
  ollama pull qwen2.5:7b-instruct   # any chat-capable model works
  ```

## Quick start

```bash
go build ./...

# Create the schema (SQLite + vector table)
go run ./cmd/econdata init-db --db-path ./output/econdata.db

# Extract all metrics and load them into SQLite (FRED/EIA metrics skip without keys)
go run ./cmd/econdata extract --metrics all --db

# Embed the catalog (requires Ollama)
go run ./cmd/econdata vectorize

# Ask a question grounded in the catalog
go run ./cmd/econdata chat --question "What is the latest US GDP?"
```

Common options: `--config PATH`, `--db-path PATH`, `--entities PATH`,
`--vec PATH`, `--output-dir DIR`, `--lake-dir DIR`. `extract` also accepts
`--metrics all|gdp_usd,population`, `--db` (load SQLite), and the lake tier flags
`--bronze --silver` (each tier is independent); `vectorize` accepts `--reembed` and
`--recent-points N`; `chat` accepts `--k N --show-sources --show-tools --system FILE`.
Press Ctrl+C to cancel a running command: it unwinds gracefully, returns exit code 130,
and leaves no partial lake partition (tier writes are atomic). `extract --dry-run` exits
2 without touching the database or lake.

### Parquet staging lake

Data can be staged through a two-tier Parquet layout; SQLite remains the serving store:

```bash
# Bronze and silver in one pass
go run ./cmd/econdata extract --metrics all --db --bronze --silver

# Inspect the Parquet tiers
go run ./cmd/econdata lake status
```

| Tier | Location | Format | Refresh |
| :--- | :--- | :--- | :--- |
| Bronze | `output/lake/bronze/<provider>/<dataset>/<metric>/` | Parquet, raw series | Append-only, one file per run (atomic temp+move) |
| Silver | `output/lake/silver/<metric>.parquet` | Parquet, typed observations | Partition overwritten per run (atomic temp+move) |

Bronze and silver partitions are written to a temporary file in the same directory and
atomically moved into place, so an interrupted write leaves the prior partition intact.
`lake status` skips any unreadable partition (logging a warning that names the metric)
instead of failing the whole page.

A run with no tier flags keeps the original behaviour and writes only SQLite.

**What reads where.** Structured analytics, chat tool calls, the vectorizer, and the
dashboard all read SQLite (`output/econdata.db`); there is no serving-mode switch.
`ECONDATA_LAKE_DIR` relocates the Parquet lake. Existing installs must re-run
`extract --metrics all --db` (the source data is re-fetchable from DBnomics).

### Operations

```bash
# Read-only readiness check; exits non-zero only on blockers
go run ./cmd/econdata doctor

# Verify database integrity and the schema/view descriptor
go run ./cmd/econdata check-db

# Consistent snapshot without stopping the app
go run ./cmd/econdata backup --to backups/econdata-$(date +%F).db
```

`doctor` checks the runtime, configuration, database presence, SQLite integrity, the
schema/view descriptor, `sqlite-vec`, Ollama/LLM reachability, and lake health.

### Run status

A run is `SUCCESS` only when every requested *known* metric succeeds, `PARTIAL` when at
least one succeeded and one failed (including derived-aggregation failures), and
`FAILED` when none did. A metric absent from the catalog is skipped without changing
the status. `dbe_pipeline_runs.metrics_extracted` counts successful metrics, so a run
that extracts nothing is recorded as `FAILED` — never `SUCCESS`.

## Web UI

```bash
go run ./cmd/econdata-web
# http://127.0.0.1:5000
```

| Page | What it does |
| :--- | :--- |
| `/` | Row counts, lake health, and the latest pipeline run |
| `/runner` | Check / Init / Extract / Vectorize / Run All with tier checkboxes, polling progress, run history, cancel |
| `/data` | Series explorer and latest snapshot (HTMX fragments) |
| `/metrics` | Per-metric coverage and year ranges |
| `/entities` | Searchable entity registry (HTMX live search) |
| `/runs` | Pipeline run history, including which tiers each run wrote |
| `/lake` | Bronze/silver Parquet state: rows, files, size, newest |
| `/builder` | Drag/resize ECharts widgets; layout saved to `output/dashboards.json` with optimistic concurrency and corrupt-file quarantine |
| `/chat` | Tool-first chat with the fixed tools and a RAG fallback |

The app is localhost-only, single-user, and runs one pipeline job at a time.
Browser assets (Bootstrap, ECharts, GridStack, HTMX 2.0.8) are vendored for offline use.

### Analytics API

| Endpoint | Returns |
| :--- | :--- |
| `GET /api/analytics/growth?metric=&entity=&kind=yoy\|cagr` | Period, value, and growth % |
| `GET /api/analytics/ranking?metric=&period=&direction=desc\|asc` | Ranked entities with values |
| `GET /api/analytics/correlation?metricA=&metricB=&period=` | Pearson `r` over aligned entities |
| `GET /api/analytics/freshness` | Latest period, row count, and lag per metric |

The same data also backs `/api/overview`, `/api/coverage`, `/api/series`,
`/api/snapshot`, `/api/entities`, `/api/runs`, `/api/lake/status`, `POST /api/chat`, and
the job/dashboard endpoints.

## Configuration

Settings come from `config/appsettings.json`, then environment variables (which win),
then CLI path overrides. Copy `config/appsettings.example.json` to
`config/appsettings.json` to create a local file; it is gitignored because it may
contain API keys. Main variables:

| Variable | Default |
| :--- | :--- |
| `ECONDATA_SQLITE_PATH` | `./output/econdata.db` |
| `OUTPUT_DIR` | `./output` |
| `ECONDATA_LAKE_DIR` | `./output/lake` |
| `CONFIG_PATH` | `./config/metrics.json` |
| `ECONDATA_ENTITIES_PATH` | `./config/entities.json` |
| `DBNOMICS_BASE_URL` | `https://api.db.nomics.world/v22` |
| `FRED_API_KEY` | empty (FRED metrics skip without it) |
| `EIA_API_KEY` (or `EIA_API`) | empty (EIA metrics skip without it) |
| `ECONDATA_SQLITE_VEC_PATH` | parsed for compatibility; the embedded extension is used |
| `OLLAMA_HOST` | `http://127.0.0.1:11434` |
| `OLLAMA_EMBEDDING_MODEL` | `nomic-embed-text` |
| `LLM_BASE_URL` | `http://127.0.0.1:11434/v1` |
| `LLM_MODEL` | `qwen2.5:7b-instruct` |
| `LOG_LEVEL` | `INFO` |

Both JSON catalogs are validated before anything runs. Metrics require a unique,
non-empty `metric_code`, a known `provider`, `metric_name`/`dataset`/`indicator_code`/`unit`,
and a parsable `unit_normalization`. Entities require unique codes, resolvable
aliases/memberships, and no duplicate aliases. A bad entry fails the load with a message
naming it.

## Project layout

```
cmd/econdata        CLI entry point
cmd/econdata-web    JSON API + server-rendered pages + HTMX fragments
internal/config     Env/file config, catalogs, entity seed, paths
internal/store      SQLite factory, schema/migration, bulk upsert, loader
internal/extract    DBnomics/FRED/EIA providers, retries, paging
internal/transform  Period parsing and safe unit normalization
internal/entities   Alias/ISO3/unknown entity resolution
internal/aggregation Derived sum/mean rows with half-coverage
internal/pipeline   Extract -> transform -> load runner
internal/lake       Bronze/silver Parquet tiers
internal/analytics  Read queries and lake status
internal/ai         Ollama embedder and LLM client
internal/catalog    vec0 store, vectorizer, coverage reader
internal/chat       Tools, validator, RAG, orchestrator
internal/jobs       Single-job service, progress, log sink
internal/dashboard  Layout validation, revisions, quarantine
internal/web        Page/fragment handlers, templates, static assets
internal/logging    Rotating file + console logging
web/templates       Go html/template pages and fragments
web/static          Vendored Bootstrap/ECharts/GridStack/HTMX, builder.js
web/tests           Playwright smoke tests
testdata            Deterministic fixture and captured goldens
config/             Metrics and entity seed data
sql/sqlite/         SQLite schema DDL
```

## Tests

```bash
bash scripts/verify-go.sh            # gofmt + vet + go test -race + build
go test ./...                        # full hermetic suite
go test ./internal/api -run TestGoldens
bash scripts/verify-go-ui.sh         # Playwright 1.65.1 browser smoke tests
go test -count=1 -coverpkg=./internal/... -coverprofile=output/coverage/go.out ./internal/...
python3 scripts/coverage-go.py
```

Tests are hermetic: SQLite files live under the system temp directory, hosts point
`OUTPUT_DIR`/`ECONDATA_LAKE_DIR`/`ECONDATA_LOG_DIR` at temp locations, and the checked-in
`testdata/fixture.sql` seeds deterministic data, so a run never writes the repository's
`output/` or `logs/`. The catalog tests use the real embedded `sqlite-vec`.
No network or Ollama is needed.

## Documentation

- [`docs/GO_MIGRATION.md`](docs/GO_MIGRATION.md) — Go architecture, parity decisions,
  commands, and known gaps.
- [`docs/CUTOVER.md`](docs/CUTOVER.md) — the completed Phase 5 cutover checklist and the
  coverage ratchet.
- [`docs/DATA_SOURCES.md`](docs/DATA_SOURCES.md) — providers, series IDs, units,
  frequencies, and the keys each source needs.
- [`docs/CI.md`](docs/CI.md) — required checks and the coverage gate.
- [`docs/DEPLOY.md`](docs/DEPLOY.md) — operational runbook.
- [`CHANGELOG.md`](CHANGELOG.md) — release history.

## Derived aggregates

Metrics opt in via an `"aggregation": "sum" | "mean"` key in `config/metrics.json`
(default `"none"`). For each aggregate entity in `config/entities.json` memberships, the
pipeline computes rows from member observations when coverage is at least 50% of members
with data. Membership references are validated on load: every aggregate and member must
resolve to a declared entity, so a typo fails the load instead of silently dropping a
member. Derived rows live in `dbe_derived_observations` and surface through
`v_observations_all` with `source_kind = "derived"`; raw rows keep
`source_kind = "raw"`. Analytics endpoints expose `source_kind` on series/snapshot points
and separate derived counts in coverage; multi-entity series label derived rows too.
Series and ranking order are deterministic: ties break on `entity_code`, `source_kind`,
`end_date`, then `id`.

Derived rows are part of the read surface: growth, ranking, and correlation queries read
`v_observations_all`, so aggregate entities participate. Ranking still excludes inactive,
aggregate, and placeholder entities; freshness stays raw-only; the latest snapshot keeps
one row per series and prefers a raw row over a derived row at the same newest period.

Schema changes are versioned in `dbe_schema_meta` (`schema_version = 2`). Opening a v1
database backs it up to `<db>.pre-v2.bak`, rebuilds `dbe_entities`/`dbe_metrics` without
vocabulary CHECK constraints in one transaction, verifies foreign keys, and is a no-op on
later runs. `entity_type`, `category`, and `frequency` are validated from the JSON catalogs
in `internal/config` when the config loads; adding a value is a config change, not a
table rebuild. Fresh DDL intentionally has no vocabulary CHECKs either, so fresh and
migrated databases behave the same. `check-db`/`doctor` require `schema_version = 2` and
the full expected table/view set; an old version or dropped view is a blocker.
