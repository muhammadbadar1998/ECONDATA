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
