# Abstractions

## Extracted (keep these boundaries)

- `Data/BulkUpsert` + dialect (SQLite named parameters, DuckDB positional).
- `Data/RegistryRows` + `Data/CodeMap` (shared seed-row builders and code->id cache).
- `Aggregation/AggregationSql` (one derived-aggregation CTE for both stores).
- `Analytics/AnalyticsQueries.LatestSeries` (one latest-per-series CTE).
- `Catalog/CoverageReader` (one typed coverage query for both stores).
- `Configuration/AppPaths` + Web composition (one path/DI root; one `GoldTier`).
- `Cli/PipelineSelection` + `Cli/PipelineStatus` (shared selection/status semantics).
- `WebDataClient` + `ChatAnswerService` (direct page services; stable API endpoints).

## Proposed

- `src/EconData.Web/Endpoints/*`: group `/api/*` mappings into registration modules used
  by `Program.cs`; share the `StoreAvailable` predicate and
  `EndpointResults.DatabaseUnavailable` instead of repeating the guard per endpoint.
