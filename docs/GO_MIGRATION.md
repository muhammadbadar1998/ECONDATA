# Go + HTMX architecture

The Go port replaced the .NET host in Phase 5 (see `docs/CUTOVER.md`). The .NET source is
no longer in the tree; the captured `testdata/goldens` and the driver ADR preserve the
reference behaviour.

## Layout

| Path | Purpose |
|---|---|
| `cmd/econdata` | CLI (`init-db`, `check-db`, `backup`, `doctor`, `extract`, `lake`, `vectorize`, `chat`). |
| `cmd/econdata-web` | Localhost HTTP server: JSON API, server-rendered pages, HTMX fragments. |
| `internal/config` | Env/file config, catalog, entity seed, path resolution. |
| `internal/store` | SQLite factory, schema init/verify/migrate, bulk upsert, loader. |
| `internal/analytics` | Read queries and lake status. |
| `internal/aggregation` | Derived sum/mean rows with the half-coverage rule. |
| `internal/entities` | Alias/ISO3/unknown entity resolution. |
| `internal/webread` | 30 s single-flight read-through cache facade. |
| `internal/cache` | TTL cache with generation invalidation. |
| `internal/pipeline` | Extraction → transform → load runner, Parquet tier selection. |
| `internal/extract` | DBnomics, FRED, EIA v2 providers with retry/redaction. |
| `internal/lake` | Bronze/silver Parquet (pinned `parquet-go`). |
| `internal/catalog` | vec0 store, document builders, coverage reader, vectorizer. |
| `internal/ai` | Ollama embedder + OpenAI-compatible chat client. |
| `internal/chat` | Tool-first orchestrator, validator, RAG answerer. |
| `internal/jobs` | Single-job service, progress, in-memory log sink. |
| `internal/dashboard` | Layout validation, CAS/revision, quarantine. |
| `internal/web` | `html/template` pages and HTMX fragment handlers. |
| `internal/logging` | Rotating log files (`logs/econdata.txt`, dated/latest files). |
| `testdata/fixture.sql` | Deterministic read fixture (3 countries, 2 metrics). |
| `testdata/goldens/` | .NET-captured JSON/CSV responses, asserted by `TestGoldens`. |
| `web/static` | Vendored Bootstrap, GridStack, ECharts, HTMX 2.0.8, `app.css`, `builder.js`. |
| `web/templates` | Page and fragment templates. |
| `web/tests` | Playwright smoke tests for the Go host. |

## Commands

```bash
go build ./...
bash scripts/verify-go.sh       # gofmt + go vet + go test -race + build
go run ./cmd/econdata init-db --db-path /tmp/econdata.db
go run ./cmd/econdata check-db --db-path /tmp/econdata.db
go run ./cmd/econdata extract --metrics gdp_usd --db
go run ./cmd/econdata-web       # http://127.0.0.1:5000
python3 scripts/make-fixture.py # regenerate testdata/fixture.sql from output/econdata.db
bash scripts/capture-goldens.sh # needs the archived .NET host (not in this tree)
bash scripts/verify-go-ui.sh     # Playwright smoke tests for the Go host
python3 scripts/coverage-go.py   # Go coverage report/gate (see docs/CUTOVER.md)
```

All path overrides accept absolute or repo-relative paths. The root is discovered by
walking up for `go.mod`.

## SQLite / sqlite-vec

`modernc.org/sqlite` + blank import of `modernc.org/sqlite/vec` provides sqlite-vec
v0.1.9 with no CGO. See `docs/adr/0001-go-sqlite-driver.md`. `ECONDATA_SQLITE_VEC_PATH`
is still parsed but the embedded extension is used, so `native/sqlite-vec/` is no
longer required by the Go binaries.

## Verified parity decisions

- Response DTOs keep the existing snake_case field names (analytics, jobs, logs,
  dashboard) and camelCase for chat/metric catalog, matching the .NET source-gen and
  `[JsonPropertyName]` annotations.
- Job `kind`/`state` are integers on the wire.
- `/not-found` returns 200 with the not-found page (status-code re-execution is
  replaced by an explicit route + catch-all, preserving the observable behaviour).
- Missing database: pages render 200 with a warning, `/api/*` (except `/api/lake/status`,
  `/api/catalog/metrics`, and jobs) returns 503 `{"error":"database not initialized"}`.
- CSV uses the same header, RFC 4180 quoting, and formula neutralization on text fields.
- Vectors are little-endian float32, byte-identical to `DocumentFormatting.EncodeVector`.
- Read-model values are cached for 30 s with single-flight loads detached from request
  cancellation and a generation counter for invalidation.

## Operational notes

- The builder autosaves with optimistic concurrency (`expected_revision`); a stale save
  returns 409 and the page offers Reload latest / Overwrite this tab. A plain PUT without
  the parameter keeps the legacy API contract.
- Playwright smoke coverage lives in `web/tests/ui-smoke.cjs` and runs with
  `bash scripts/verify-go-ui.sh` (pinned Playwright 1.65.1).
- The coverage gate is a ratchet (64% floor; 65% measured); raise it as tests are added. The former
  100% .NET contract is documented in `docs/CUTOVER.md`.
- `scripts/parity.sh` and `scripts/capture-goldens.sh` require the archived .NET host and
  skip/fail cleanly when it is absent.
