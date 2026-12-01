# Developer Guide

## Project posture

`ECONDATA` is a **C# 15 / .NET 11** ETL, analytics, and chat service. The pipeline
extracts normalized macro-economic series from the DBnomics REST API, transforms
them (entity resolution, typed dates, unit normalization, dedupe), and performs
idempotent bulk UPSERTs into a **local SQLite** database (`dbe_*` schema), with an
optional bronze/silver Parquet staging lake. Chat is **tool-first**: objective questions run fixed,
parameterized queries; an optional semantic layer embeds metric/entity/series
summaries for explanatory questions (read-only).

The former Python implementation and the Supabase/PostgreSQL backend have been
removed. The SQLite database is a single file; there are no server credentials.

## Prerequisites

- **.NET SDK 11** (`global.json` pins `11.0.1xx`).
- **Ollama** (only for `vectorize` + `chat`):
  ```bash
  ollama serve
  ollama pull nomic-embed-text        # 768-dim embeddings
  ollama pull qwen2.5:7b-instruct     # chat model (any chat-capable model works)
  ```

## Setup

```bash
dotnet build EconData.slnx
dotnet run --project src/EconData.Cli -- init-db
```

Paths default to the repository root (resolved by walking up to `EconData.slnx`).
Override with `--config`, `--db-path`, `--entities`, `--vec`, `--output-dir`.

## Common tasks

```bash
# Verify the SQLite schema (integrity + dbe_* table count)
dotnet run --project src/EconData.Cli -- check-db

# Full ETL for all metrics into SQLite
dotnet run --project src/EconData.Cli -- extract --metrics all --db

# A subset of metrics
dotnet run --project src/EconData.Cli -- extract --metrics gdp_usd,population --db

# Embed catalog + series summaries into dbe_embeddings (sqlite-vec cosine)
dotnet run --project src/EconData.Cli -- vectorize

# Force re-embedding every document
dotnet run --project src/EconData.Cli -- vectorize --reembed

# Ask the catalog a question
dotnet run --project src/EconData.Cli -- chat --question "What is the latest US GDP?"
dotnet run --project src/EconData.Cli -- chat --k 5 --show-sources

# Tests + formatting
dotnet test EconData.slnx
dotnet format EconData.slnx --verify-no-changes
```

## Coverage policy

`scripts/verify.sh --enforce-coverage` requires 100% line and ≥90% branch coverage for
hand-written files. `scripts/coverage-exclusions.txt` accepts whole-file globs or literal
paths only; `path:line` entries are rejected by `scripts/coverage.py` because they drift
when code moves. Prefer a test or a narrow constructor seam for defensive branches. When a
process-level branch truly cannot be raised in-process, extract it behind a method marked
`[ExcludeFromCodeCoverage]` and put `// coverage-exclusion: <reason>` on the preceding
comment. `tests/EconData.Tests/CoveragePolicyTests.cs` enforces no line ranges, existing
literal paths, and justified attributes.

## Web app (`src/EconData.Web`)

Blazor Server + Minimal API, localhost only:

```bash
dotnet run --project src/EconData.Web    # http://127.0.0.1:5000
```

| Project | Responsibility |
| :--- | :--- |
| `src/EconData.Core` | Config, extraction/transform/load, analytics, vector catalog, `PipelineRunner`, NLog |
| `src/EconData.Cli` | `init-db`, `check-db`, `extract`, `vectorize`, `chat` |
| `src/EconData.Web` | Pages (`/`, `/runner`, `/data`, `/metrics`, `/entities`, `/runs`, `/lake`, `/chat`, `/builder`) + `/api/*` |
| `tests/EconData.Tests` | Core unit + hermetic SQLite integration tests |
| `tests/EconData.Web.Tests` | `WebApplicationFactory<Program>` API tests, `JobService` tests, layout store tests |

`Directory.Build.props` enables nullable, analyzers, and
`TreatWarningsAsErrors=true`; new `.cs` files need a trailing newline and a clean
`dotnet format` run.

### Web DI and services

`Program.cs` is the composition root. `AppPaths.Resolve(root, config)` computes every
path once (schema, sqlite-vec, database, metrics/entities, output, dashboard, lake); DI
registers them and constructs `AnalyticsService`, `LakeStatusService`, and `Vectorizer`.

Interactive pages do not call the public API. They inject `WebDataClient`, which delegates
to `WebReadModel`, `AnalyticsService`, `MetricsCatalog`, `DashboardLayoutStore`,
`JobService`, and `InMemoryLogSink` in-process with the same DTO shapes the endpoints
return. `ChatAnswerService` is the single chat entry point for the Chat page and
`/api/chat`; `LLMException`/`EmbeddingException` become a friendly `intent = "error"`
answer. Do not add a page `HttpClient` or a loopback policy.

`ISeriesSource` and `IEmbedder` still own their `HttpClient` instances because they mutate
timeouts/headers; those are backend clients, not page self-calls.

`WebReadModel` caches read-model snapshots through `ReadThroughCache` (single-flight,
TTL). `Invalidate` bumps a generation and clears both the cache and the in-flight map, so
a caller that starts after invalidation (for example on pipeline completion) starts a
fresh load. A stale load still completes for waiters that already hold it, but it cannot
cache its result or evict the newer in-flight entry.

### Jobs

- `IJobExecutor.ExecuteAsync(JobRequest, IProgress<JobProgressUpdate>, CancellationToken)`
  is the test seam (`FakeJobExecutor` in Web tests).
- `JobService` enforces single concurrency: `TryStart` returns `false` while a job
  is running. State is guarded by one lock; `Snapshot()` returns deep copies. Each job
  owns a CTS that is disposed when the job terminates; `StopAsync` cancels and awaits the
  running task and is wired to `ApplicationStopping` so shutdown does not race writes.
- `PipelineJobExecutor` runs `Check`, `Init`, `Extract`, `Vectorize`, and `RunAll`
  (init → extract all with DB load → vectorize), mapping
  `PipelineProgress`/`VectorizeProgress` into `JobProgressUpdate` and per-metric
  step lines. Cancellation is cooperative (`Cancel(jobId)` → linked CTS).
- `InMemoryLogSink` is an NLog target that keeps the last 500 entries with a monotonic sequence;
  `BeginJob` tags entries and `EndJob` (called in the job `finally`) clears the tag, so
  post-job HTTP/background lines are untagged. `/runner` polls `/api/jobs/current` and
  `/api/jobs/{id}/log?since=N`.
- `PipelineProgress`/`VectorizeProgress` hooks are optional parameters placed
  before `CancellationToken`; keep existing positional callers working.

### Dashboard builder

Layouts persist to `output/dashboards.json`:

```json
{
  "version": 1,
  "widgets": [
    {
      "id": "w_series", "type": "series",
      "title": "USA - GDP (current US$)",
      "x": 0, "y": 0, "w": 6, "h": 3,
      "config": { "entity": "USA", "metric": "gdp_usd", "category": null }
    }
  ]
}
```

- Types: `series`, `coverage`, `snapshot`, `runs`; grid is 12 columns.
- Validation: `x` 0–11, `y` 0–1000, `w`/`h` 1–12, ≤ 24 widgets, unique ids
  (≤ 64 chars), title ≤ 120, config strings ≤ 64.
- `DashboardLayoutStore.LoadWithStatus()` quarantines a corrupt or invalid file to
  `.corrupt-<utc>.bak`, returns the four-widget default with a warning, and the Builder
  suppresses autosave until the warning is acknowledged. `Load()` returns the layout only.
- A missing file returns the default; a saved empty widget list is valid and round-trips
  (removing the last widget is saveable and reloads as the empty state).
  `SaveAsync` validates and writes atomically.
- Each save writes a monotonically increasing `revision`. `TrySaveAsync(layout, expected)`
  compares under the store gate and returns a conflict (leaving the file unchanged) when a
  newer revision exists; `SaveAsync` is the force path. The Builder reloads its revision,
  shows a conflict alert with **Reload latest** / **Overwrite this tab**, and pauses
  autosave until resolved.
- Endpoints: `GET|PUT /api/dashboard/layout`. See README for the full API table.
- `wwwroot/js/dashboard.js` (ES module) owns GridStack/ECharts instances:
  `initGrid`, `renderCharts`, `resizeCharts`, `disposeChart`, `dispose`.
  Drag/resize is debounced into `[JSInvokable] OnLayoutChanged`; Blazor owns
  widget state and debounce-saves the layout. Re-init is keyed to a structural
  version counter, not every render.
- Browser assets are vendored and tracked under `wwwroot/vendor/`:
  Bootstrap 5.x, ECharts 6.1.0 (`echarts.min.js`), GridStack 14.0.0
  (`gridstack-all.js` + `gridstack.min.css`) with licenses and
  `vendor/README.md`. Refresh by re-downloading the pinned versions; never use a
  CDN. (The old `wwwroot/lib/` tree is ignored by `.gitignore`, which is why the
  assets live under `vendor/`.)

### Web troubleshooting

| Symptom | Fix |
| :--- | :--- |
| UI unstyled / charts missing | Verify `wwwroot/vendor/**` exists and `App.razor` uses the `vendor/` paths |
| `sqlite-vec` fails to load | The exception names the resolved path and `ECONDATA_SQLITE_VEC_PATH`; restore `native/sqlite-vec/<rid>/vec0.*` or point the env var at it. `init-db` and `doctor` report this without crashing. |
| Doctor warns the Parquet tiers are missing | Run `extract --metrics all --db --bronze --silver` (staging is optional; SQLite serves analytics). |
| Dashboard resets to defaults | Check write access to `output/`; a corrupt layout is quarantined as `.corrupt-<utc>.bak` and the Builder asks for acknowledgment before autosaving |
| Job start returns `409` | Another job is running; wait or cancel it on `/runner` |
| No live logs | Confirm the NLog target is registered via `LoggingSetup.Build`/`AddNLog` in `Program.cs` |
| Web tests hang on a job | Use `FakeJobExecutor` and always release/cancel blocked runs |

The integration tests are hermetic: they run against a temporary SQLite file,
including a real `sqlite-vec` kNN round-trip. The offline unit tests use a deterministic
fake embedder; no Ollama is needed for the default `dotnet test` run.

### Chat evals (golden answers)

`tests/EconData.Web.Tests/ChatEvals` runs the real chat stack (Ollama embedder,
`sqlite-vec`, vectorizer, RAG answerer, LLM, orchestrator, `ChatAnswerService`) against a
temporary database seeded by the real pipeline with a pinned 4-country x 4-metric x 5-year
universe. It is opt-in and skipped unless `ECONDATA_CHAT_EVALS=1`.

Prerequisites: a running Ollama with `nomic-embed-text` and a chat model
(`ollama pull <model>`), plus `LLM_MODEL`/`OLLAMA_HOST` if not using defaults.

```bash
# One live run: 8 random, category-stratified cases; prints the seed.
ECONDATA_CHAT_EVALS=1 dotnet test EconData.slnx --filter "FullyQualifiedName~ChatEvalTests"

# Reproduce a run, run the whole pool, or change the sample size.
ECONDATA_CHAT_EVALS=1 ECONDATA_CHAT_EVAL_SEED=12345 dotnet test EconData.slnx --filter "FullyQualifiedName~ChatEvalTests"
ECONDATA_CHAT_EVALS=1 ECONDATA_CHAT_EVAL_ALL=1 dotnet test EconData.slnx --filter "FullyQualifiedName~ChatEvalTests"
ECONDATA_CHAT_EVALS=1 ECONDATA_CHAT_EVAL_SAMPLE=4 dotnet test EconData.slnx --filter "FullyQualifiedName~ChatEvalTests"
```

Assertions are deterministic (`tests/EconData.Web.Tests/ChatEvals/cases.json`): numeric values
match after commas, percent signs, and k/thousand/million/billion/trillion suffixes; phrase,
ordering, tool, and source expectations are checked directly. A failing case is a product
finding, not a prompt-tuning opportunity. The case-pool, sampler, and assertion helpers have
regular CI tests and run without Ollama.


## Configuration

Settings come from `config/appsettings.json`, then environment variables (which
win), with compiled defaults. `config/appsettings.json` is gitignored because it may
hold API keys; copy `config/appsettings.example.json` to create it. Without it, the
compiled defaults below apply.

| Variable | Default | Meaning |
| :--- | :--- | :--- |
| `ECONDATA_SQLITE_PATH` | `./output/econdata.db` | SQLite database file |
| `OUTPUT_DIR` | `./output` | Log directory |
| `ECONDATA_LAKE_DIR` | `./output/lake` | Parquet lake root (bronze/silver) |
| `ECONDATA_SQLITE_VEC_PATH` | `./native/sqlite-vec/<rid>/vec0.{dll,so,dylib}` | sqlite-vec extension |
| `CONFIG_PATH` | `./config/metrics.json` | Metric catalog |
| `ECONDATA_ENTITIES_PATH` | `./config/entities.json` | Entity/alias/membership seed |
| `DBNOMICS_BASE_URL` | `https://api.db.nomics.world/v22` | Source API |
| `FRED_API_KEY` | *(empty)* | FRED daily series; missing key skips those metrics |
| `EIA_API_KEY` (or `EIA_API`) | *(empty)* | EIA weekly series; missing key skips those metrics |
| `OLLAMA_HOST` | `http://127.0.0.1:11434` | Embedding service base URL |
| `OLLAMA_EMBEDDING_MODEL` | `nomic-embed-text` | Embedding model (768-dim) |
| `OLLAMA_TIMEOUT` | `60` | Per-request timeout for *embedding* calls |
| `OLLAMA_EMBEDDING_BATCH_SIZE` | `32` | Texts per embedding request |
| `LLM_BASE_URL` | `http://127.0.0.1:11434/v1` | OpenAI-compatible base URL |
| `LLM_API_KEY` | *(empty)* | Bearer token; header omitted when empty |
| `LLM_MODEL` | `qwen2.5:7b-instruct` | Chat model (must be chat-capable) |
| `LLM_TIMEOUT` | `120` | Timeout for one *chat completion* |
| `LLM_TEMPERATURE` | `0.2` | Lower = more factual |
| `RAG_TOP_K` | `8` | Documents retrieved per question |
| `RAG_RECENT_POINTS` | `5` | Trailing observations per `entity_metric` document |
| `LLM_MAX_TOKENS` | `1024` | `max_tokens` on chat-completion requests (`0` omits it) |
| `RAG_CONTEXT_MAX_CHARS` | `12000` | Maximum characters of retrieved context sent to the LLM; longer context is truncated |
| `RAG_MIN_SIMILARITY` | `0.0` | Minimum cosine similarity for a retrieved document; below it the answerer returns its no-context reply without an LLM call |
| `LOG_LEVEL` | `INFO` | NLog minimum level |

`LLM_TIMEOUT` is deliberately separate from `OLLAMA_TIMEOUT`: chat completions
generate tokens and are far slower than embedding calls.

### Extraction HTTP retries

`HttpJsonFetcher` is the single retry path for DBnomics, FRED, and EIA. It retries only
408, 429, 5xx, network/timeout errors, and malformed JSON; other 4xx responses throw
`HttpStatusException` (an `HttpRequestException` carrying `StatusCode`) after one call.
A `Retry-After` delta or date overrides exponential backoff, and caller cancellation is
re-thrown without retrying or logging.

### Performance harness

`scripts/perf/seed.py` builds a synthetic SQLite database (1M observations by default) and
`scripts/perf/measure.sh` reports p50/p95 for every UI/API endpoint. It runs in warm mode
by default; `--cold` sends `Cache-Control: no-cache`, which `WebReadModel` honors by
bypassing the read-through cache, so cold query cost is measured instead of serialization.
The report also covers growth, ranking, correlation, unfiltered snapshot, and filtered
entity search.

## Parquet staging lake

Data can be staged as bronze → silver (`src/EconData.Core/Lake/`); SQLite is the sole
serving store:

| Tier | Class | Storage | Semantics |
| :--- | :--- | :--- | :--- |
| Bronze | `BronzeTier` | `bronze/<provider>/<dataset>/<metric>/<run>.parquet` | Append-only; one row per `RawSeries` with JSON `dimensions`/`periods`/`values` |
| Silver | `SilverTier` | `silver/<metric>.parquet` | Whole-partition overwrite from `DataTransformer` output |

Bronze and silver files are written to a sibling temporary file and atomically moved into
place (the silver `.count` sidecar is written after the move), so an interrupted write or
crash leaves the previous partition readable. `lake status` calls
`BronzeTier.RowCountsAsync`/`SilverTier.RowCountsAsync`, which catch an unreadable
partition, log a warning naming the metric, and continue rather than failing the page.
`PipelineRunner.RunAsync(metrics, loadToDb, PipelineTiers?)` drives the bronze/silver
staging tiers. With no `PipelineTiers` the runner writes SQLite only and leaves the lake
untouched. `AnalyticsService` always reads SQLite (read-only), so the `/api/*` JSON
contract is unchanged.

## Logging

NLog writes to `output/logs/pipeline_<date>.log` and a size-bounded rolling
`output/pipeline.log` (5 MB × 5), and **all components also append to
`logs/econdata.txt` at the solution root** (daily + 20 MB roll, 14 archives). Chat
mirrors this to `chat_<date>.log` / `chat.log` with the console on **stderr** (so
piped answers stay on stdout). The HTTP pipeline logs every request with method,
path, status, and latency; the CLI logs each command's success or exit code.

## Chat (tool-first, with RAG)

A read-only assistant. `ChatOrchestrator` classifies each question as **objective** or
**subjective** and takes one of two paths. There is no raw SQL and no writes.

### How a question is routed

| Question | Path | Source of truth |
| :--- | :--- | :--- |
| Values, latest/earliest, comparisons, rankings, catalog lists | Tool calls | SQLite analytics |
| Definitions, explanations, "why"/"how" | RAG | `dbe_embeddings` documents |

Intent classification is an LLM call that must return `{"intent":"objective"}` or
`{"intent":"subjective"}`. If it fails, the question falls back to RAG rather than
guessing a tool.

### Objective questions — tool calls (primary)

`ChatTools` defines six fixed tools, each backed by a parameterized query over
`AnalyticsService`/the catalog (never generated SQL):

| Tool | Answers |
| :--- | :--- |
| `get_series` | Full time series for one entity and metric |
| `get_latest` | Most recent value(s), optionally filtered |
| `compare_entities` | One metric across several entities |
| `rank_entities` | Highest/lowest entities for a metric |
| `list_metrics` | Catalog metric codes and names |
| `list_entities` | Seed entity codes and names |

`ChatToolValidator` checks the proposed name and arguments before dispatch. The model
may call up to three tools in sequence; each result is returned to it as text, and a
tool failure is reported to the model rather than replaced by a guessed answer.

Every attempt is recorded as a `ChatToolCallRecord`: tool name, validated arguments,
`ok` / `invalid` / `failed`, the formatted row count (`0` for a valid empty result), and
the error text for rejected or failed calls. `/api/chat` returns these as `toolCalls`,
the `/chat` page renders a collapsible **Query used (N)** block, and the CLI prints them
with `--show-tools` or the REPL `tools` command. The record is additive; `ToolsUsed`
remains a derived list of attempted tool names for older callers.

### Explanatory questions — RAG

The question is embedded, the top-k documents are retrieved from `dbe_embeddings`
(`sqlite-vec`, cosine), and the model answers **from those documents only**, citing
the `doc_key`s used. Each `entity_metric` document carries coverage (count, year
range), the latest value, min/max with years, and the N most recent points.

RAG alone cannot answer arbitrary historical years outside those recent points or
cross-entity aggregates — those are objective questions and go through tools, where
`get_series` returns the full series.

### Prerequisites
1. A populated structured store is required for tool calls:
   ```bash
   dotnet run --project src/EconData.Cli -- extract --metrics all --db
   ```
   RAG additionally needs the vector catalog:
   ```bash
   dotnet run --project src/EconData.Cli -- vectorize
   ```
2. A **chat-capable** model is available on the LLM endpoint. For local Ollama,
   embeddings and chat are separate models (`nomic-embed-text` + a chat model).

### Commands
```bash
dotnet run --project src/EconData.Cli -- chat                                   # REPL
dotnet run --project src/EconData.Cli -- chat --question "latest US GDP"        # one-shot
dotnet run --project src/EconData.Cli -- chat --question "latest US GDP" --show-tools
dotnet run --project src/EconData.Cli -- chat --k 5 --show-sources
dotnet run --project src/EconData.Cli -- chat --system prompts/rag.txt
```
REPL commands: `help`, `tools` (re-print the last answer's tool calls), `sources`
(re-print the last answer's sources), `reset` (clear the in-memory transcript),
`exit`/`quit` (or Ctrl-D). History is capped at the last 10 turns and is never persisted.

### Troubleshooting
| Symptom | Fix |
| :--- | :--- |
| Non-zero exit at startup | The embedding service or `LLM_BASE_URL` is unreachable; the message names which. |
| `[error] ... rejected the credentials (HTTP 401)` | Set `LLM_API_KEY`, or clear it for a local server. |
| `[error] ... no /chat/completions route (HTTP 404)` | `LLM_BASE_URL` must point at the OpenAI-compatible root (usually `.../v1`); a missing Ollama model also returns 404. |
| `no choices ... Is 'x' a chat-capable model?` | `ollama pull <model>` or set `LLM_MODEL` to a chat model. |
| "I don't have any catalog data that covers that" (RAG path) | Nothing relevant was retrieved; the LLM was not called. Run `vectorize` if the table is empty. |

## Vector catalog design

- Documents live in `dbe_embeddings`; each row is identified by
  `(doc_key, doc_type)` and carries a `doc_hash` (SHA-256 of the canonical content).
- `vectorize` embeds only documents whose hash changed plus any orphans (rows in
  the table not present in the freshly-built set). `--reembed` recomputes every vector.
- Vectors are stored in a sqlite-vec `vec0` table (`float[768]`, cosine); search is
  `similarity = 1 - distance`.
- `entity_metric` documents embed a **value summary** so a RAG answer can quote a
  number without a second query. Because `doc_hash` hashes the content, changing
  the summary changes the hash; re-running `vectorize` immediately after reports
  `embedded=0` (the idempotency check).

## sqlite-vec

The loadable extension is vendored under `native/sqlite-vec/<rid>/` (pinned to
v0.1.9). `VectorStore` loads it per connection and manages the `dbe_embeddings_vec`
`vec0` table alongside `dbe_embeddings`. To support another platform, add its RID
directory from the matching sqlite-vec release asset (see `native/sqlite-vec/README.md`).

## Derived aggregates

Opt-in via the `aggregation` key in `config/metrics.json` (`sum`/`mean`, default `none`). Computed rows are stored in `dbe_derived_observations` and exposed through `v_observations_all` with `source_kind = "derived"`. Read paths (`/api/series`, `/api/snapshot`, `/api/coverage`) expose `source_kind` and separate derived counts; `GetSeriesForEntities` also labels derived rows. Ordering is deterministic: series and rankings break ties on `entity_code`, `source_kind`, `end_date`, then `id` (the latest-series CTE already breaks on `start_date`/`end_date`/raw-first/`id`).

`AggregationSql` is the single 50%-coverage CTE executed by SQLite `DerivedAggregator`. Growth, ranking, and correlation read
`v_observations_all` and therefore include derived aggregate entities; ranking filters
inactive/aggregate/placeholder entities and freshness stays raw-only. The latest snapshot
uses `ROW_NUMBER` with raw preferred over derived at the newest period, so one series yields
one row.

### Schema versions and vocabularies

`dbe_schema_meta(schema_version = 2)` records the generation. `SchemaInitializer` migrates a
v1 database once: it copies the file to `<db>.pre-v2.bak`, rebuilds `dbe_entities` and
`dbe_metrics` without CHECK constraints via create-new/copy/drop/rename in a transaction,
runs `PRAGMA foreign_key_check`, and commits; failures roll back and leave the backup.
Later opens are no-ops. `entity_type`, `category`, and `frequency` are validated from
`Configuration/Vocabulary.cs` when the JSON catalogs load, so vocabulary changes are config
changes. `check-db` reports `integrity_check`, table count, and `schema_version`.


## Run status and `metrics_extracted`

A pipeline run records `SUCCESS` only when every requested *known* metric succeeds.
If any metric fails (extraction error or aggregation failure) the status is `PARTIAL`
when at least one metric succeeded, or `FAILED` when none did. A metric that is skipped
because it is not in the catalog is non-fatal and does not change the status.

`dbe_pipeline_runs.metrics_extracted` counts metrics that were **successfully extracted**
(not the number requested).

A run that extracts nothing (no requested metric succeeds) is recorded as `FAILED`
with `metrics_extracted = 0`, never `SUCCESS`. The Web job resolves requested metrics
against the catalog exactly like the CLI and surfaces "No valid metrics requested"
when none resolve, so an all-unknown request never runs. `observations_skipped` is the row-level skip count (non-numeric, non-finite, or unparseable rows), distinct from metric-level skipped outcomes.
