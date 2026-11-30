# Optimizations

## Open (from the simplify program, 2026-11-30)

- **Aggregation query still under target.** The shared `AggregationSql` CTE measured
  22.1 ms -> 19.0 ms median (1.16x) on a 200-member/24k-row SQLite fixture; the target
  was >=10x, and 400 members/48k rows was parity/slower. Correctness and SQLite/DuckDB
  parity are covered. Next: test a composite `(metric_id, entity_id)` index and/or tune
  the CTE before claiming a speed win. Evidence: `.kilo/work/ISSUES.md`; simplify-plan
  ledger Phase 1.
- **Vector coverage perf unmeasured.** Phase 5 deleted the full-materialisation path
  before capturing a before/after, so no 5x claim is made. `CoverageReader` now streams
  one series at a time. Next: measure the 1M-observation document build before/after and
  record memory.
- **Test polling windows.** `JobApiTests.WaitForTerminalAsync` and
  `GoldConnectionPoolTests.BoundsConcurrency` still use bounded `Task.Delay` polling
  because no in-process completion signal exists. Next: introduce a gate/seam and remove
  the delays.

## Deferred candidates

- **P2-15 tree-shaken ECharts.** The vendored full bundle is lazy-loaded on Builder only;
  a tree-shaken build needs a JS toolchain, which the UI-performance envelope excludes.
- **P2-14 chat token streaming.** Chat remains request/response; SSE needs an LLM contract
  plus a running Ollama in CI. Deferred as optional.

## Audit 2026-11-30 - measured findings

Baseline: `python3 scripts/perf/seed.py --db-path /tmp/kilo/audit/perf.db --observations
1000000`; endpoint p50/p95 via `measure.sh --label audit-baseline` (warm, 1.1-1.7 ms);
cold query timings and plans via `python3` `sqlite3` on the same 1M-row file.

- **[OPT-001] [P2] Unfiltered `/api/snapshot` materializes the global latest window before
  `LIMIT`.** Evidence: `Analytics/AnalyticsService.cs:248-251,293-295` uses
  `UnfilteredLatestSnapshotSql` (the `v_latest_metrics_snapshot` view) when entity and
  metric are both absent; the view ranks the full raw `UNION ALL` derived set
  (`sql/sqlite/schema.sql:199-226`). Measured: cold `LIMIT 200` p50 **1896.6 ms**
  (min 1883.6); warm cached endpoint 1.2/1.3 ms. Plan: `SCAN o` + `SCAN d` + `SCAN` of the
  ranked subquery + `USE TEMP B-TREE FOR ORDER BY` twice. Impact: the default Data-page
  snapshot call pays ~1.9 s on 1M rows. Proposed fix: precompute latest-per-series into a
  refreshed table (end of pipeline/rebuild) or use an index-backed groupwise max, or require
  entity/metric. Acceptance: cold plan has no full `v_observations_all` scan and latency is
  recorded. Verification: Tier 2. Status: open.
- **[OPT-002] [P2] `/api/entities` aggregates all observations for every search.** Evidence:
  `Analytics/AnalyticsService.cs:337-345` groups `dbe_observations` and
  `dbe_derived_observations` before `LIMIT`; `Web/Services/WebReadModel.cs:56-61` runs
  `q`/`type` searches uncached. Measured: cold `q=E0001&limit=1` p50 **35.1 ms** (min 35.0);
  warm endpoint 1.4/1.6 ms. Plan shows two full `SCAN ... GROUP BY` + temp B-trees.
  Proposed fix: count only the limited result set (correlated subquery/`LEFT JOIN` on
  `idx_dbe_observations_entity`) or maintain per-entity counts. Acceptance: filtered plan
  touches only the matching entity; recorded latency drops with identical output.
  Verification: Tier 2. Status: open.
- **[OPT-003] [P3] Perf harness reports warm-cache latency only.** Evidence:
  `scripts/perf/measure.sh:75-80` warms then issues 20 sequential curls inside the 30 s TTL
  (`Web/Services/WebReadModel.cs:13`), so overview/coverage/entities/series/snapshot/
  freshness numbers are cache+serialization costs; growth/ranking/correlation are not
  measured. Impact: query-layer regressions are invisible. Proposed fix: add a cold/cache-
  busted mode and the missing analytic endpoints. Acceptance: report separates cold and
  warm numbers and covers all endpoints. Verification: Tier 2. Status: open.
- **[OPT-004] [P3] Redundant indexes duplicate UNIQUE-constraint prefixes.** Evidence:
  `sql/sqlite/schema.sql:35` `idx_dbe_entities_code` vs `:24` UNIQUE; `:66` vs `:54`;
  `:123` `idx_dbe_observations_metric` vs `:120` UNIQUE `(metric_id, ...)`; `:49` vs `:46`;
  `:92` vs `:90`; `:105` vs `:103`; `:157` vs `:155` exact duplicate. Impact: pure write
  amplification on the hot upsert path; the observations index is asserted by
  `SchemaParityTests.cs:99-121`. Proposed fix: drop prefix duplicates and update the test.
  Acceptance: hot-query `EXPLAIN QUERY PLAN` is unchanged. Verification: Tier 2.
  Status: open.
- **[OPT-005] [P3] `JsonDocument` is not disposed on hot read paths.** Evidence:
  `Catalog/VectorStore.cs:178-180` parses and clones without `using`;
  `Lake/SilverTier.cs:213-214` never disposes. Impact: per-hit/per-partition pooled buffer
  retention on RAG search and `lake status`. Proposed fix: `using var doc = ...`.
  Acceptance: behavior unchanged; memory does not grow per call. Verification: Tier 2.
  Status: open.
- **[OPT-006] [P4] Three bare long-lived `HttpClient` singletons have no handler
  rotation.** Evidence: `Web/Program.cs:83,89,119` construct `new HttpClient()` with the
  default handler. Impact: external provider DNS/IP changes are not observed until the
  connection idles; no central retry/handler policy. Proposed fix: `IHttpClientFactory` or
  `SocketsHttpHandler.PooledConnectionLifetime`. Acceptance: extract/chat/export still work.
  Verification: Tier 2. Status: open.

## Phase 2 measured results (2026-11-30)

- [DONE] OPT-001: unfiltered snapshot now limits entity/metric pairs first and ranks only
  those. 1M-row cold p50 38.5 ms / p95 42.9 ms (baseline cold p50 1896.6 ms); warm 1.3/1.7
  ms. `EXPLAIN QUERY PLAN` has no `v_observations_all` scan and uses
  `sqlite_autoindex_dbe_observations_1`/derived index probes. Guard:
  `AnalyticsServiceTests.UnfilteredSnapshotPlan_DoesNotScanTheGlobalView`.
- [DONE] OPT-002: `/api/entities` limits entities before computing alias/observation
  counts. Filtered cold p50 1.4 ms / p95 1.6 ms (baseline filtered p50 35.1 ms); plan uses
  `idx_dbe_observations_entity` and `idx_dbe_derived_obs_entity`. Guard:
  `AnalyticsServiceTests.FilteredEntitiesPlan_UsesTheEntityIndex`.
- [DONE] OPT-003: `measure.sh --cold` sends `Cache-Control: no-cache` and the report covers
  growth/ranking/correlation/unfiltered snapshot/filtered entities; warm remains the
  default. Cold and warm runs recorded above.
- [DEFERRED] Aggregation-target and vector-document perf items need a dedicated benchmark;
  no code change is claimed without numbers.

- [DONE] OPT-004: dropped seven prefix-duplicate indexes (`entities_code`,
  `entity_aliases_provider`, `metrics_code`, `sources_provider`,
  `entity_membership_aggregate`, `observations_metric`, `embeddings_key`); UNIQUE
  constraints cover them. Schema DDL drops them on existing DBs, the migration no longer
  recreates them, `SchemaParityTests.RedundantPrefixIndexesAreAbsent` guards it, and the
  snapshot/entity plan tests are unchanged. Commit `6737c4d` follow-up.

- [DONE] OPT-005: `VectorStore.Search` and `SilverTier` dispose their `JsonDocument`s
  (`using var`), so pooled buffers are not retained per hit/partition. Behavior unchanged;
  vector/lake tests green.
- [DONE] OPT-006: Web creates its three backend `HttpClient`s with a `SocketsHttpHandler`
  whose `PooledConnectionLifetime` is 5 minutes, so DNS/IP changes and connection pools are
  rotated without changing callers. Extract/chat/embedder tests green.

## Phase 2 status (2026-11-30)

All six optimization findings are closed with evidence: OPT-001/002 (bounded snapshot and
entity queries, measured), OPT-003 (cold/warm harness), OPT-004 (redundant indexes),
OPT-005 (JsonDocument disposal), OPT-006 (HTTP handler lifetime). Remaining perf work is
the pre-existing aggregation-target/vector-perf notes, not these IDs.
