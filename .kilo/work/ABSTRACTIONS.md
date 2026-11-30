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

## Audit 2026-11-30 - proposed

- **[ABS-001] [P3] Shared store-agnostic observation write seam.** Paired with SIM-003:
  extract `ObservationRowBuilder` plus shared entity/parent-link helpers used by
  `Data/DatabaseLoader.cs` and `Lake/GoldTier.cs`, leaving only parameter binding and SQL
  dialect in each store. Acceptance: SQLite/DuckDB parity tests green, no behavior change.
  Verification: Tier 0+2. Needs-decision: yes. Status: open.
- **[ABS-002] [P3] One pipeline execution contract.** Paired with SIM-004: move selection,
  tier resolution, run status, and outcome mapping into a Core helper both the CLI
  (`Commands/PipelineCommands.cs`) and the Web executor (`Services/PipelineJobExecutor.cs`)
  call. Acceptance: parity test for identical selection/tier/status. Verification: Tier 2.
  Needs-decision: yes. Status: open.
- **[ABS-003] [P3] Config validation boundary.** Paired with ISS-022/ISS-023: one
  `Vocabulary`-backed validator shared by `MetricsCatalog` and `EntitySeed` (ids,
  providers, required fields, aggregation, aliases, membership references) so an invalid
  catalog fails at load with a named entry. Acceptance: invalid fixtures throw
  `InvalidDataException`. Verification: Tier 1. Status: open.
- **[ABS-004] [P4] Shared page load-error/retry banner.** Paired with ISS-039: a small
  `LoadErrorBanner` component (message + retry callback) instead of a generic load-state
  wrapper, keeping each page's loader and DTOs separate. Acceptance: transient failures
  recover on Retry. Verification: Tier 2 + `verify-ui.sh`. Status: open.

## Phase 2 status (2026-11-30)

- [OPEN] ABS-001 observation-write seam: not extracted yet (deferred with SIM-003).
- [OPEN] ABS-002 one pipeline execution contract: not extracted yet; CLI/Web still diverge
  (paired with SIM-004).
- [PARTIAL] ABS-003 config-validation boundary: catalog/seed validation now lives in their
  loaders, but no shared boundary type was introduced; re-evaluate if a third consumer
  appears.
- [OPEN] ABS-004 shared page load-error/retry banner: pending with ISS-039.

- [DONE] ABS-004: shared retryable `ErrorBanner` is used by Overview, Metrics, Runs, and
  Lake with loader callbacks. Commit `a96566d`.
- [DEFERRED] ABS-001/SIM-003 and ABS-002/SIM-004: extracting a shared observation-write
  seam and a single pipeline execution contract are T3 design work; intentionally not
  bundled into this correctness branch.

- [DONE] ABS-001: extracted `ObservationWrite` (missing entities + typed rows) used by
  `DatabaseLoader` and `GoldTier`; behavior is covered by both store suites. Commit `4ae4ef4`.
