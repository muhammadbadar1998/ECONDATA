# Progress

## .NET 11 / C# 15 migration + UI verification (complete; pending push)

Plan of record: `.kilo/plans/1794957729968-fix-defects-and-100-coverage-plan.md` (in progress).

Done:
- Migrated to SDK `11.0.100`, `net11.0`, C# 15; centralised build settings and upgraded
  Microsoft runtime packages to 11.0.0.
- Fixed the .NET 11 `BL0016` Blazor analyzer by guarding dashboard JS interop; script
  failures now render an inline warning.
- Data/Entities/Metrics/Runs/Lake pages: guarded loaders + deferred initial loads; Data
  page rejects placeholder selections; Builder edit preserves growth config; grid JS
  disposes the GridStack instance when the last widget is removed.
- Added tests for chat intent badges, log-sink capacity/filtering, layout-store validation,
  stale job progress, and the widget edit path.
- Coverage gate now measures branches over included files, not generated Razor code.

Evidence (observed):
- `dotnet build EconData.slnx` → 0 warnings / 0 errors.
- `dotnet test EconData.slnx` → **391 passed** (275 Core + 116 Web).
- `dotnet format EconData.slnx --verify-no-changes` → clean.
- `bash scripts/verify.sh --coverage` → `verify: ok`; baseline lines Core 92.5%, CLI
  71.6%, Web 91.0%. 100% line coverage is **not** met yet.

## Sprint 3 close-out (complete)

Plan of record: `.kilo/plans/1792630353409-sprint3-open-items-serving-store-and-runbook.md` (closed).

Done:
- `ECONDATA_SERVING_STORE` (`auto | gold | sqlite`) for structured analytics only
  (`AnalyticsService`), strict `gold` fails fast; Web wiring; CLI/Web Vectorizer now
  receives a `GoldTier` for document building. Commit `4e6d7cc`.
- Analytics API (`growth`, `ranking`, `correlation`, `freshness`) with Web tests.
  Commit `b5f7128`.
- Format drift fixed (`6aa2976`); README/AI-first/CHANGELOG refreshed (`2b2d40f`).
- Startup validation: `AnalyticsService` resolved before `app.Run()` so strict `gold`
  fails at startup with actionable message.
- Analytics UI: Builder widgets (`growth`, `ranking`, `correlation`, `freshness`)
  added to the type list, with config inputs and `BuildXOptionAsync` builders;
  each renders a chart or an inline error. Overview freshness card added.
  Metrics page columns (`Derived`, `Latest period`) added.
- `lake import-from-sqlite --dry-run` + parity summary; `--write-silver` flag
  materialises silver partitions; `ImportSummary` returns per-table counts and
  mismatch status. Commit `4b7a85f`.
- Backfill runbook in `docs/DEPLOY.md`. Commit `cee6c23`.
- Intermittent Core test failure closed: `SqliteConnection.ClearAllPools()` removed
  from `Dispose()` in 8 test classes; full suite green 3 consecutive runs.

## Verification hardening (complete; CI green on push `9ad44eb`)

Plan of record: `.kilo/plans/1792946522875-sprint3-closeout-plan.md`.

Done, with observed evidence recorded in that plan's ledger:

- Reverted the unnecessary `internal` widening of `GoldTier` helpers (extraction dropped).
- `LakeImportCommand` extracted with injected writers; `Program.cs` now delegates.
- `LakeImportCommandTests` (5 tests); mutation-proven: ignoring `dryRun` fails
  `DryRun_ReturnsZeroAndLeavesGoldEmpty`.
- `scripts/verify.sh` (build + test + format, optional `--uat`): observed `verify: ok`.
  `scripts/verify.sh --uat` end-to-end: dry-run left gold at 0, write-silver → build-gold
  parity `ok`. Empty source DB → exit `1` with `not run:` (never green).
- `scripts/check-ledger.sh`: skips in-progress plans; a seeded complete plan with `TODO`
  exits `1`.
- `.github/workflows/ci.yml` added; CI green on push `9ad44eb` (vec0.so fix), 276 tests.
- `CHANGELOG.md` drift (`lake build-gold --rebuild`) fixed; `LakeCommands` +
  `DocCommandTests` guard (mutation-proven with `lake frobnicate`).
- Verification Protocol (tiers 0–4, mutation and dry-run recipes) added to `AGENTS.md` and
  `.kilo/WORKFLOW.md`; `.kilo/agent` fiction removed.

All CI-verified: `bash scripts/verify.sh` → `verify: ok`; `git push origin main` → CI green.

## Current state

- Gate: build 0 warnings/0 errors; **391 tests** (275 Core + 116 Web);
  `dotnet format --verify-no-changes` clean. `bash scripts/verify.sh` → `verify: ok`.
- SQLite stays required for `sqlite-vec` and chat; gold serves structured analytics.
- Coverage baseline: Core 92.5%, CLI 71.6%, Web 91.0% lines; the 100% gate is not met.
- Deferred: decomposition of `GoldTier`, `Builder.razor`, `AnalyticsService` and the
  CLI switch; browser-level click-through of every button (page/route smoke only).

## History (archived)

- Phase 3 medallion ingestion: complete and pushed — `ef8fcaa`, `cee6c23`, `e4250f6`,
  `f7976d9`, `a6a61d7`.
- Sprint 3 implementation: `5b72255`, `7b4cdad`, `d10b46b`.
- Verification fixes: `4b7a85f`, `6aa2976`.
- Docs: `ae3e8f5`, `2b2d40f`.
- Sprint 3 close-out: `1792946522875-sprint3-closeout-plan.md`, `1792630353409-sprint3-open-items-serving-store-and-runbook.md`.
- Verification hardening: `9ad44eb` (CI green).
- .NET 11 migration + UI verification: pending push.
