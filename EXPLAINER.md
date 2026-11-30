# EconData — Architecture & Codebase Explainer

Developer/architecture manual for the .NET 11 + SQLite/DuckDB implementation of the
Global Economic Data Extraction Pipeline.

---

## Quick reference

| Task | Command |
| :--- | :--- |
| Build | `dotnet build EconData.slnx` |
| Init SQLite schema | `dotnet run --project src/EconData.Cli -- init-db` |
| Init gold schema | `dotnet run --project src/EconData.Cli -- lake init` |
| Check schema | `dotnet run --project src/EconData.Cli -- check-db` |
| Readiness check | `dotnet run --project src/EconData.Cli -- doctor` |
| Full pipeline into SQLite | `dotnet run --project src/EconData.Cli -- extract --metrics all --db` |
| Full pipeline into the lake | `dotnet run --project src/EconData.Cli -- extract --metrics all --bronze --silver --gold` |
| Lake status / rebuild | `dotnet run --project src/EconData.Cli -- lake status` · `... lake rebuild` |
| Backfill gold from SQLite | `dotnet run --project src/EconData.Cli -- lake import-from-sqlite` |
| Vectorize catalog | `dotnet run --project src/EconData.Cli -- vectorize` |
| Ask a question | `dotnet run --project src/EconData.Cli -- chat --question "..."` |
| Tests | `dotnet test EconData.slnx` |

---

## Solution layout

```
EconData.slnx
Directory.Build.props          # net11.0, C# 15, nullable, analyzers, warnings-as-errors
global.json                    # pins the .NET SDK
config/
  metrics.json                 # metric catalog (unchanged from the Python era)
  entities.json                # canonical entities + aliases + memberships
  appsettings.example.json     # template; copy to appsettings.json (gitignored, may hold API keys)
sql/sqlite/schema.sql          # normalized SQLite DDL + views
sql/duckdb/schema.sql          # DuckDB gold DDL + views
native/sqlite-vec/             # vendored sqlite-vec loadable extension (v0.1.9)
src/EconData.Core/             # class library: all domain + services
src/EconData.Core/Lake/        # bronze/silver Parquet + DuckDB gold
src/EconData.Cli/              # console app: command dispatch (Program.cs)
tests/EconData.Tests/          # xUnit tests
output/                        # econdata.db, lake/, logs (gitignored)
```

### Core modules (Python → C#)

| Python (former) | C# |
| :--- | :--- |
| `config.py` | `Configuration/AppConfig`, `MetricsCatalog` |
| `extractor.py` | `Extraction/DBnomicsExtractor` (implements `ISeriesSource`) |
| `helpers.py` | `Transform/PeriodParser`, `Transform/UnitNormalizer` |
| `transformer.py` | `Transform/DataTransformer` |
| `entities.py` | `config/entities.json` + `Entities/EntitySeed` |
| `entity_resolver.py` | `Entities/EntityResolver` |
| `db.py` / `db_loader.py` | `Data/SqliteConnectionFactory`, `Data/SchemaInitializer`, `Data/DatabaseLoader`, `Data/BulkUpsert`, `Data/RegistryRows`, `Data/CodeMap` |
| `embeddings.py` / `llm.py` | `Ai/OllamaEmbedder`, `Ai/LLMClient` |
| `vectorizer.py` | `Catalog/Vectorizer`, `Catalog/VectorStore`, `Catalog/CoverageReader` |
| `rag.py` / `chat.py` | `Chat/ChatOrchestrator`, `Chat/ChatTools`, `Chat/ChatToolValidator`, `Rag/RagAnswerer`, `Cli/Chat/ChatRepl`, `Cli/Chat/ChatCommand` |
| `main.py` | `Cli/Program`, `Cli/PipelineRunner` |
| `logging_config.py` | `Logging/LoggingSetup` (NLog) |

---

## Idempotent UPSERT strategy

The pipeline is safe for recurring runs; it never wipes existing data and
incrementally upserts via `ON CONFLICT` clauses keyed on stable natural keys. SQLite and
DuckDB share one chunked implementation (`Data/BulkUpsert`) with a named/positional dialect,
one registry-row builder (`Data/RegistryRows`), one code→id loader (`Data/CodeMap`), and one
derived-aggregation CTE (`Aggregation/AggregationSql`).

- `dbe_observations` dedupe key: `(metric_id, entity_id, start_date, end_date)`
  (`DO UPDATE` on `val`, `raw_val`, `unit`, `period_str`, `extracted_at`).
- Registry tables (`dbe_entities`, `dbe_entity_aliases`, `dbe_metrics`,
  `dbe_metric_synonyms`, `dbe_sources`, `dbe_entity_membership`) are upserted from
  `config/entities.json` + `config/metrics.json`.
- Unknown provider codes are registered deterministically (never fabricated names).
- Bulk upserts are chunked to stay under the bound-parameter limit of the target store
  (SQLite **and** DuckDB).
- Gold (DuckDB) uses the same natural keys but binds **positional `?`** parameters and
  declares no `FOREIGN KEY` constraints — DuckDB's `ON CONFLICT` rewrite trips them.
  Stale rows are reconciled with `lake rebuild` (temporary file, validate, swap), never
  with `DELETE`. Validation reads `COUNT(*)` per metric back from the staged DuckDB file,
  so a gold-side dedupe or drop cannot pass on an attempted-row count. `lake
  import-from-sqlite` additionally compares per-table value checksums (observation and
  derived payloads), and any mismatch leaves the live gold untouched.
- Bronze and silver Parquet partitions are written to a sibling temporary file and
  atomically moved into place; the silver `.count` sidecar follows the move. An
  interrupted write therefore leaves the previous partition intact, and `lake status`
  skips and warns about an unreadable partition instead of throwing.

Typed `DATE` ranges (`start_date`, `end_date`, stored as ISO-8601 text) replace the
old free-text period column, so chronological ordering is correct.

---

## Extending via JSON (`config/metrics.json`)

All metrics, indicators, providers, and period ranges are defined in
`config/metrics.json`. No code changes are needed to add a metric. The catalog is
validated on load: codes must be unique and non-empty, `provider` must be known,
`metric_name`/`dataset`/`indicator_code`/`unit` are required, and
`unit_normalization` is parsed up front; an invalid entry throws `InvalidDataException`
naming it.

| Field | Purpose |
| :--- | :--- |
| `frequency` | `Annual` / `Quarterly` / `Monthly` / `Weekly` / `Daily` |
| `base_unit` | Canonical unit observations are normalized to |
| `unit_normalization` | Safe arithmetic expression over `x` (raw value) → `base_unit` |
| `dimension_key` | Which dimension carries the entity (`country` / `ref_area` / `LOCATION` / `weo-country-code`) |
| `entity_scope` | `country` or `aggregate` |
| `synonyms` | Keywords used to build the metric's semantic document |
| `aggregation` | `none` / `sum` / `mean` for aggregates |
| `entity_type` | `country` (default) or `commodity` |
| `entity_dimension` | Dimension whose value selects the entity (e.g. `COMMODITY`, `geo`) |
| `fixed_entity_code` | Canonical entity when the series carries no entity dimension |
| `dimension_filters` | Fixed provider dimension filters (DBnomics-style JSON object) |

`pipeline_settings.default_start_year` / `default_end_year` bound metrics that omit their
own `start_year`/`end_year`; `RAG_RECENT_POINTS` controls how many trailing observations
each `entity_metric` document carries in both CLI and Web vectorization.

### Adding a historical indicator

```json
{
  "metric_code": "fdi_inflows_gdp",
  "metric_name": "Foreign Direct Investment, Net Inflows (% of GDP)",
  "category": "historical",
  "provider": "WB",
  "dataset": "WDI",
  "indicator_code": "BX.KLT.DINV.WD.GD.ZS",
  "unit": "% of GDP",
  "base_unit": "% of GDP",
  "frequency": "Annual",
  "dimension_key": "country",
  "entity_scope": "country",
  "synonyms": ["FDI", "foreign direct investment"],
  "description": "Foreign direct investment are the net inflows of investment to acquire a lasting management interest.",
  "start_year": 1970,
  "end_year": 2026
}
```

### Adding a long-term forecast (OECD 2024–2060)

```json
{
  "metric_code": "forecast_gdp_longterm_oecd",
  "metric_name": "OECD Real GDP Long-Term Forecast (2024-2060)",
  "category": "forecast",
  "provider": "OECD",
  "dataset": "DP_LIVE",
  "indicator_code": "GDPLTFORECAST",
  "unit": "USD Millions (2015 PPP)",
  "base_unit": "USD Millions (2015 PPP)",
  "unit_normalization": "x*1000000",
  "frequency": "Annual",
  "dimension_key": "LOCATION",
  "entity_scope": "country",
  "description": "Long-term projections of real GDP from OECD up to 2060.",
  "start_year": 2024,
  "end_year": 2060
}
```

### Adding a commodity or keyed series

Commodity and inventory providers are catalog-driven too. A DBnomics commodity metric
declares its entity dimension and filters:

```json
{
  "metric_code": "commodity_price_usd",
  "provider": "IMF",
  "dataset": "PCPS",
  "indicator_code": "PCPS:USD",
  "entity_type": "commodity",
  "entity_dimension": "COMMODITY",
  "dimension_filters": { "FREQ": ["M"], "REF_AREA": ["W00"], "UNIT_MEASURE": ["USD"] }
}
```

A keyed series that has no entity dimension uses a fixed entity instead:

```json
{
  "metric_code": "brent_crude_price_daily",
  "provider": "FRED",
  "dataset": "series",
  "indicator_code": "DCOILBRENTEU",
  "entity_type": "commodity",
  "fixed_entity_code": "COMM_BRENT",
  "frequency": "Daily"
}
```

`ISeriesSource` dispatch is by `provider`: `FRED` and `EIA` use their keyed extractors,
everything else uses DBnomics. Missing `FRED_API_KEY`/`EIA_API_KEY` skips those metrics
with a warning; the run still succeeds. The catalog rejects a metric that sets both
`fixed_entity_code` and `entity_dimension`, an unknown `entity_type`, or dimension filters
for FRED/EIA.

---

## Entity resolution

Provider dimension codes are resolved to canonical entities in this order:
curated alias cache (`config/entities.json`), live `dbe_entity_aliases` lookup, an
ISO-3 heuristic for WB/OECD/IMF, then deterministic registration of unknowns.
Non-entity codes (`ANNUAL`, `NA`, ...) are refused. No human name is fabricated
from period/series strings. The seed is validated on load: entity codes must be unique
and non-empty, aliases must resolve and be unique per `(provider, provider_code)`, and
every membership aggregate and member must be a declared entity, so a typo fails the
load instead of silently dropping a row.
Aliases, memberships, and metric synonyms are reconciled with config on every seed (keys
absent from the catalog are deleted in the same transaction); entities, metrics, and sources
remain append-only to protect observation foreign keys.
Auto-registered entities are written in the same SQLite transaction as their observations,
so a failed observation write leaves no orphan entity rows. Gold rebuild/import sweeps
abandoned `econdata.rebuild.*` / `.econdata-import-*` stage files older than an hour before
starting.

---

## Serving model (SQLite vs DuckDB gold)

`ECONDATA_SERVING_STORE` selects where **structured analytics** read:

| Value | Behaviour |
| :--- | :--- |
| `auto` (default) | Gold when `output/lake/gold/econdata.duckdb` is ready (schema + at least one observation), else SQLite |
| `gold` | Gold only; fail fast if it is missing |
| `sqlite` | SQLite only, even when gold exists |

The unfiltered snapshot first limits the entity/metric pairs with index probes and ranks
only those; entity search computes alias/observation counts only for the limited entity
set, so neither query scans the full observation tables.

Backend HTTP clients use a `SocketsHttpHandler` with a five-minute
`PooledConnectionLifetime`, so provider connection pools rotate without changing callers.

SQLite always holds the `sqlite-vec` index, so `vectorize` and chat retrieval use it
regardless of mode. Gold holds the structured `dbe_*` tables, views, and derived
aggregates; analytics opens it read-only (`ACCESS_MODE=READ_ONLY`). Structured analytics
return the same `source_kind` labels and deterministic ordering on both engines: series
and rankings break value/date ties on `entity_code`, `source_kind`, `end_date`, then `id`.

## Semantic catalog & vector search

- Documents (types `metric`, `entity`, `entity_metric`) live in `dbe_embeddings`,
  identified by `(doc_key, doc_type)` with a `doc_hash` (SHA-256 of the content).
- `entity_metric` documents carry a **value summary**: observation count and year
  range, the latest value/year, min/max with years, and the `RAG_RECENT_POINTS`
  most recent `year=value` pairs.
- `vectorize` embeds only documents whose hash changed plus orphans; `--reembed`
  recomputes every vector. Re-running reports `embedded=0` (idempotency check).
- Vectors are stored in a sqlite-vec `vec0` table and searched by cosine distance
  (`similarity = 1 - distance`).

## Chat (tool-first, with RAG)

Read-only. `Chat/ChatOrchestrator` classifies each question as `ChatIntent.Objective`
or `ChatIntent.Subjective` and takes one path:

- **Objective** — values, latest/earliest, comparisons, rankings, catalog lists — uses
  a tool-calling loop over `Chat/ChatTools`: six fixed, parameterized queries
  (`get_series`, `get_latest`, `compare_entities`, `rank_entities`, `list_metrics`,
  `list_entities`). `ChatToolValidator` checks names and arguments, the model may call
  up to three tools, and each result returns as text. No raw SQL and no writes.
- **Subjective** — definitions, explanations — uses `Rag/RagAnswerer`: embed the
  question, retrieve top-k documents, answer **from those documents only**, and cite
  the `doc_key`s used. Empty retrieval short-circuits with a canned "no data" answer
  and never calls the LLM.

If intent classification fails, the question falls back to the RAG path.

---

## Troubleshooting

| Symptom | Cause / fix |
| :--- | :--- |
| `Unknown metric code` | The code is not in `config/metrics.json`. |
| Unknown entity codes logged | Registered deterministically; review and add an alias to `config/entities.json` if needed. |
| `no /chat/completions route (HTTP 404)` | `LLM_BASE_URL` must point at the OpenAI-compatible root (usually `.../v1`); a missing Ollama model also returns 404. |
| Chat says "I don't have any catalog data…" | Nothing relevant was retrieved; run `vectorize` if `dbe_embeddings` is empty. |