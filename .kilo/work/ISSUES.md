# Issues

## Open

- None for Phase 0.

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
