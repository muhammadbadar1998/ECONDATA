# Simplifications

## Landed (simplify program, 2026-11-29/30)

- One persistence kernel: `BulkUpsert` + dialects replaced three upsert copies;
  `RegistryRows` + `CodeMap` replaced duplicated registry seeding and per-metric id maps.
- One derived aggregation: `AggregationSql` replaced the SQLite N+1 path; SQLite and gold
  share the CTE.
- One analytics query layer: `AnalyticsQueries.LatestSeries` replaced the duplicated
  latest CTE; `GetSeriesForEntities` is one query.
- One coverage reader: `CoverageReader` replaced the SQLite/gold copies and full-table
  materialisation.
- SQLite schema views are defined once; the v2 migration replaced vocabulary CHECK
  rebuilds.
- Page self-HTTP and `LoopbackPolicy` are deleted; Runner/Builder/Chat call services
  directly.
- CLI handlers live under `src/EconData.Cli/Commands/`; `Program.cs` is dispatch-only.

## Remaining

- **Web endpoint split (Phase 6.4 remainder).** Every `/api/*` map remains inline in
  `src/EconData.Web/Program.cs`. Next: move endpoint groups to
  `src/EconData.Web/Endpoints/*` behind one registration call; keep JSON shapes and tests
  unchanged.
