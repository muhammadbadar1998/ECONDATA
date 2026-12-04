# Developer Guide

`ECONDATA` is a **Go 1.26 + HTMX** ETL, analytics, and chat service. The pipeline pulls
macro indicators from DBnomics/FRED/EIA, resolves entities and units, and upserts them
into a local SQLite database. Analytics, chat tools, and the web UI read SQLite; an
optional bronze/silver Parquet lake stages raw and typed data. `sqlite-vec` is embedded
through `modernc.org/sqlite/vec`.

## Requirements

- Go 1.26+ (pure Go, no CGO).
- Ollama only for `vectorize`/`chat` (`nomic-embed-text` plus a chat model).

## Commands

```bash
go build ./...
go run ./cmd/econdata init-db
go run ./cmd/econdata check-db
go run ./cmd/econdata extract --metrics all --db
go run ./cmd/econdata extract --metrics gdp_usd,population --db
go run ./cmd/econdata vectorize
go run ./cmd/econdata vectorize --reembed
go run ./cmd/econdata chat --question "What is the latest US GDP?"
go run ./cmd/econdata-web                 # http://127.0.0.1:5000
bash scripts/verify-go.sh                 # gofmt + vet + go test -race + build
bash scripts/verify-go-ui.sh              # Playwright smoke tests
```

Path overrides: `--config`, `--db-path`, `--entities`, `--vec`, `--output-dir`,
`--lake-dir`, `--schema`. The repository root is discovered by walking up for `go.mod`.

## Package map

| Package | Responsibility |
|---|---|
| `internal/config` | `AppConfig` (file → env → override), `AppPaths`, catalog/entity seed validation, vocabulary. |
| `internal/paths` | Root discovery, path resolution, lake paths, run ids, sanitization. |
| `internal/store` | SQLite factory (read-write/read-only pragmas), schema init/verify/migrate, bulk upsert, loader, code maps. |
| `internal/extract` | DBnomics paging, FRED/EIA series, retry policy, provider routing. |
| `internal/transform` | Period parsing (date range + frequency) and safe unit normalization. |
| `internal/entities` | Provider alias lookup, ISO3 fallback, deterministic unknown registration. |
| `internal/aggregation` | Derived sum/mean rows with the half-coverage rule. |
| `internal/pipeline` | Selection, transform, runner, outcomes/status, tier flags. |
| `internal/lake` | Bronze/silver Parquet writers/readers, `.count` sidecars. |
| `internal/analytics` | Coverage, series, snapshot, runs, growth, ranking, correlation, freshness, lake status. |
| `internal/ai` | Ollama embedder, OpenAI-wire LLM client, retries/error mapping. |
| `internal/catalog` | Document formatting/hashing, vec0 store, coverage reader, vectorizer. |
| `internal/chat` | Six tools, validator, RAG, orchestrator. |
| `internal/jobs` | Single-job service, progress/steps, bounded log sink, pipeline executor. |
| `internal/dashboard` | Layout validation/messages, defaults, revisions/CAS, quarantine. |
| `internal/cache`, `internal/webread` | 30s single-flight read-through cache with generation invalidation; read model. |
| `internal/web` | Page/fragment handlers and templates. |
| `internal/logging` | Rotating file sinks + console split. |

## Adding a metric

Add an entry to `config/metrics.json`; no code change is needed. Required fields are
validated at load: `metric_code` (unique), `metric_name`, `provider` (WB/OECD/IMF/
Eurostat/FRED/EIA), `dataset`, `indicator_code`, `unit`, `category`, `frequency`,
`entity_type` (`country`/`commodity`), and `aggregation` (`none`/`sum`/`mean`). Use
`dimension_filters`, `dimension_key`, `entity_dimension`, or `fixed_entity_code` for
provider-specific shapes; FRED/EIA fetch by series id and reject `dimension_filters`.
`unit_normalization` is a safe arithmetic expression over `x` (e.g. `x/1000`).

## Adding an entity/alias

Edit `config/entities.json`. Entities need unique `entity_code`, `entity_name`, and an
`entity_type` in the closed vocabulary. Aliases map `provider` + `provider_code` to a
declared entity code; duplicate aliases or unknown targets fail the load. Memberships are
validated the same way. Unknown provider codes that look like ISO-3 are accepted as
country codes; other unknown codes are registered deterministically only when a series
name is available, and known non-entity tokens (e.g. `ANNUAL`) are refused.

## SQLite and schema

`internal/store.Factory` opens read-write handles with `busy_timeout=5000`,
`foreign_keys=ON`, WAL, `synchronous=NORMAL`, `query_only=OFF`, and read-only handles with
`mode=ro` + `query_only=ON` (plus a raw read-only mode for `backup`'s `VACUUM INTO`).
`SchemaInitializer.Initialize` applies `sql/sqlite/schema.sql`; `Migrate` upgrades a v1
database, backing up to `<db>.pre-v2.bak`. The vec0 table is created at runtime, not in
`schema.sql`. `Verify` checks `integrity_check`, `schema_version=2`, and required
objects. `BulkUpsert` chunks statements under the parameter cap.

Never write directly outside the loader. Observations are deduplicated on
`(entity_code, start_date)` keeping the last value; dates use `yyyy-MM-dd` and timestamps
`yyyy-MM-ddTHH:mm:ss.fffZ`.

## Web and HTMX

`cmd/econdata-web` composes config, store, analytics, AI, chat, jobs, and the dashboard
store, then serves `/api/*` and the page mux. Pages are `html/template` files in
`web/templates`; fragments use `hx-get`/`hx-post`. `webread.ReadModel` caches reads for
30s with single-flight loads detached from request cancellation. The read model is
invalidated when a job completes (`jobs.Service` `onDone`).

The builder is a vanilla-JS island (`web/static/js/builder.js`) over GridStack and
ECharts. It loads `output/dashboards.json`, autosaves with `expected_revision` (409 on a
stale tab), and offers Reload/Overwrite. The JSON API keeps a plain PUT without the
revision parameter for compatibility.

Jobs are integer `kind`/`state` on the wire; `/api/jobs` starts one job at a time,
`/api/jobs/current` polls status, `/api/jobs/{id}/log?since=` tails the sink, and
`/api/jobs/{id}/cancel` cancels. Runner page polling is the primary update mechanism.

## Logging

`internal/logging` writes `output/logs/<basename>_<date>.log`, `output/<basename>.log`,
and `logs/econdata.txt` (or `ECONDATA_LOG_DIR/econdata.txt`) with size rotation. Console
output goes to stdout below ERROR and to stderr at ERROR+. The web host also fans out to
the in-memory job sink.

## Testing

- Hermetic tests use `t.TempDir()` and set `OUTPUT_DIR`/`ECONDATA_LAKE_DIR`/
  `ECONDATA_LOG_DIR`; never write repo `output/` or `logs/`.
- `testdata/fixture.sql` is a deterministic subset; `internal/api/golden_test.go`
  compares Go responses to `testdata/goldens/*`.
- Regenerate the fixture with `python3 scripts/make-fixture.py` and the goldens with
  `bash scripts/capture-goldens.sh` (the latter needs the archived .NET host).
- Browser smoke tests: `bash scripts/verify-go-ui.sh` (Playwright 1.65.1).
- Coverage: `scripts/coverage-go.py` over a `-coverpkg=./internal/...` profile. The CI
  floor is a ratchet (currently 39%); raise it as coverage improves.

## Troubleshooting

- **`no such table` / schema blocker**: run `check-db`; run `init-db` for a fresh DB.
- **FRED/EIA metrics skipped**: set `FRED_API_KEY` / `EIA_API_KEY`; missing keys are a
  warning, not a failure.
- **Vectorize/chat fail**: confirm `ollama serve`, `nomic-embed-text`, and the chat model;
  embedding output must be 768-dimensional.
- **Chat 503**: the body still has the chat shape with `intent: "error"`; check the LLM
  endpoint/model and the server log.
- **Builder chart blank**: ensure `#dashboard-grid .chart` has height (app.css) and that
  GridStack/ECharts loaded from `/vendor/`.
