# EconData explained

EconData is a single-binary Go + HTMX application for macroeconomic data. It has three
layers:

1. **Ingest** (`internal/extract` → `internal/transform` → `internal/pipeline` →
   `internal/store`): fetch provider series, parse periods, normalize units, resolve
   entities, and upsert observations into SQLite. Optional bronze/silver Parquet tiers
   (`internal/lake`) stage raw and typed data.
2. **Serve** (`internal/analytics`, `internal/catalog`, `internal/ai`, `internal/chat`,
   `internal/web`, `internal/api`): read SQLite for analytics, tool calls, RAG, JSON
   endpoints, and server-rendered pages. HTMX handles in-page interactions; there is a
   small vanilla-JS island for GridStack/ECharts.
3. **Operate** (`cmd/econdata`, `internal/jobs`, `internal/logging`, `internal/dashboard`):
   CLI commands, one-at-a-time jobs with polling progress, rotating logs, and a
   concurrency-safe dashboard layout file.

## Data flow

```
DBnomics/FRED/EIA
      │  raw series (period/value text)
      ▼
extract ──► transform (period range, unit normalization, entity resolution)
      │
      ├──► lake/bronze (append-only raw Parquet)
      ├──► lake/silver (typed Parquet per metric)
      └──► SQLite dbe_observations (idempotent upsert)
                 │
                 ├──► derived aggregates (dbe_derived_observations)
                 ├──► analytics views (v_observations_all, v_latest_metrics_snapshot)
                 ├──► vector catalog (dbe_embeddings + dbe_embeddings_vec)
                 └──► JSON API / pages / chat
```

`v_observations_all` unions raw and derived rows with `source_kind`. The latest snapshot
prefers raw on a tie; ranking excludes aggregates/placeholders; freshness is raw-only.

## Package map

- `internal/config`: typed config from `config/appsettings.json` → env → CLI overrides,
  plus catalog/entity validation and path resolution.
- `internal/store`: SQLite connection factory (WAL/read-only pragmas), schema
  init/verify/v1→v2 migration, chunked upsert, loader, code maps.
- `internal/extract`: DBnomics paging, FRED/EIA series, retry/redaction, composite router.
- `internal/transform`, `internal/entities`: period parsing, safe unit math, alias/ISO3/
  unknown entity resolution.
- `internal/aggregation`: derived sum/mean with the half-coverage rule.
- `internal/pipeline`: selection, outcomes/status, runner, tier flags.
- `internal/lake`: bronze/silver Parquet, atomic temp+rename, `.count` sidecars.
- `internal/analytics`: coverage/series/snapshot/runs/growth/ranking/correlation/
  freshness/lake status.
- `internal/ai`: Ollama embedder and OpenAI-wire chat client.
- `internal/catalog`: document formatting/hashing, vec0 store, coverage reader, vectorizer.
- `internal/chat`: six fixed tools, validator, RAG answerer, orchestrator.
- `internal/jobs`: single-job service, progress steps, bounded log sink, pipeline executor.
- `internal/dashboard`: layout validation, defaults, revision/CAS, corrupt-file quarantine.
- `internal/webread` + `internal/cache`: 30s single-flight read cache with generation
  invalidation.
- `internal/web`, `web/templates`, `web/static`: handlers, templates, HTMX, builder JS.
- `internal/logging`: rotating file sinks and console split.

## Why these choices

- **SQLite is the serving store.** One file, no server, WAL for concurrent readers. The
  vector index lives in the same file (sqlite-vec).
- **Pure Go SQLite.** `modernc.org/sqlite` plus its embedded `vec` package avoids CGO and
  native extension files while reading the existing vec0 data byte-for-byte.
- **Server-rendered pages + HTMX.** No client build step; Bootstrap/ECharts/GridStack/
  HTMX are vendored. The only JS is the builder island.
- **Tool-first chat.** The model chooses from six parameterized tools; it never writes
  SQL. RAG answers explanatory questions from embedded documents with citations.
- **Single job at a time.** The pipeline is disk/CPU heavy; the job service serializes
  runs, streams progress, and cancels on shutdown.

## Compatibility notes

The port preserves the observable contracts from the .NET implementation: response field
names, numeric job enums, CSV quoting/formula neutralization, vec0 float32 encoding, ISO
date/timestamp formats, the `/not-found` 200 page, and the 503 JSON error for a missing
database. `testdata/goldens` captures the reference responses. See
`docs/GO_MIGRATION.md` for the full list and `docs/CUTOVER.md` for the completed cutover.
