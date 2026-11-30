# Issues

## Open

- **Vector perf before/after not captured.** The old full-materialisation path was deleted in
  Phase 5; `CoverageReader` streams one series at a time, but no 5x claim is made.
- **Aggregation perf target not met.** On a 200-member / 24k-row SQLite fixture the shared
  CTE is 19.0 ms vs 22.1 ms for the old N+1 (1.16x, target was ≥10x); at 400 members /
  48k rows the two are within noise. The query is now shared with gold and correctness is
  covered, but Phase 3/7 should add a composite `(metric_id, entity_id)` index or tune the
  CTE before claiming a speed win.

## Notes

- `JobApiTests.WaitForTerminalAsync` and `GoldConnectionPoolTests.BoundsConcurrency` still use
  a bounded `Task.Delay` polling window; they assert asynchronous API/blocking behavior where
  no in-process completion signal exists. Revisit in Phase 7 if a seam is introduced.
- Baseline test count is 614 (446 Core + 168 Web); the plan's ≥632 target is met by later
  parity/migration tests, not by keeping duplicate helpers.

## Resolved

- Duplicate test fixtures: shared support now provides `FakeSource`, `StubEmbedder`,
  `StubChatModel`, `StubHttpHandler`, `TempStore`, `SeededPipeline`.
- Tests wrote repo `output/`/`logs/`: Playwright's real host and the in-process hosts now point
  at a temp `OUTPUT_DIR`/`ECONDATA_LAKE_DIR`/`ECONDATA_LOG_DIR`.
- Global SQLite pool clears: removed; tests use unique temp paths.

## Cross-references

- [2026-11-30] The Open items above (aggregation perf, vector perf) and the bounded
  `Task.Delay` notes are tracked with next actions in `.kilo/work/OPTIMIZATIONS.md`;
  keep the two in sync and append rather than rewrite.
