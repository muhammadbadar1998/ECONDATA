# Progress

## Simplify, Clean, Speed Up, and Harden Testing — Phase 0

Plan: `.kilo/plans/1795989532983-simplify-clean-speed-testing-plan.md` -> `.kilo/work/PLAN.md`.
Branch: `refactor/simplify-speed-testing`. Tier: T2 (Phase 0).

Done:
- 0.1 baseline captured on `origin/main` @ `8f0be1f` (build, 446+167 tests, 100% coverage,
  format, 3 Playwright tests, 1M-row endpoint p50/p95, TRX timings).
- 0.2 `scripts/test-timing.py` added (accepts files or directories, prints slowest tests/classes).
- 0.3 `tests/Shared/{FakeSeriesSource,StubEmbedder,StubChatModel,StubHttpHandler,TempStore,SeededPipeline}.cs`
  linked into both test projects; 17 nested `FakeSource` copies, 3 hash/zero embedder copies,
  2 simple chat-model copies, and the duplicate HTTP handler removed.
- 0.4 `SqliteConnection.ClearAllPools` removed from 25 files; `tests/Shared/TestEnvironment.cs`
  redirects `OUTPUT_DIR`/`ECONDATA_LAKE_DIR`/`ECONDATA_LOG_DIR` to a temp dir; Playwright's
  real host sets the same; `LoggingSetup.SolutionLogPath` honors `ECONDATA_LOG_DIR`.
- 0.5 `JobServiceTests` synchronization uses `TaskCompletionSource` gates instead of polling.

Observed:
- `dotnet build EconData.slnx` -> 0 warnings / 0 errors.
- `dotnet test EconData.slnx` -> 446 Core + 168 Web pass; 3 UI skipped.
- `bash scripts/verify.sh --enforce-coverage` -> Core/Cli/Web 100.0% lines, 100.0%
  branches, `verify: ok`.
- `dotnet format EconData.slnx --verify-no-changes` -> clean.
- `grep -R ClearAllPools tests --include='*.cs'` -> 0 matches.
- After a full run, no `output/web*.log`, `output/logs/web_*.log`, or `logs/econdata.txt`
  recreated.

Next: commit Phase 0, push branch, open Draft PR, then Phase 1.
