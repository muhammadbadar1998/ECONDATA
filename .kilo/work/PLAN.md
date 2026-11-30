# Plan — Simplify, Clean, Speed Up, and Harden Testing

Source of record: `.kilo/plans/1795989532983-simplify-clean-speed-testing-plan.md`.
Branch: `refactor/simplify-speed-testing` (from `origin/main` @ `8f0be1f`).
Tier: **T3** for persistence/schema/query designs; **T2** for execution; **T1** for docs
and mechanical test edits.

## Status

- Phase 0 (baseline + test foundation) in progress.
- Phases 1–7 not started.

## Phase 0 deliverables

| ID | Deliverable | State |
|---|---|---|
| 0.1 | Baseline on `origin/main` @ `8f0be1f`: build, tests, format, coverage, UI, perf, TRX timings | done |
| 0.2 | `scripts/test-timing.py` summarizes one or more TRX files | done |
| 0.3 | `tests/Shared/` linked into both test projects; duplicate fakes/stubs removed | done |
| 0.4 | Hermetic temp stores; `ClearAllPools` removed; no repo `output/`/`logs/` writes | done |
| 0.5 | Fixed `Task.Delay` synchronization replaced with gates | done (JobService); UI waits left for Phase 7 |
| 0.6 | Working documents initialized | this file |

## Baseline (observed)

- `origin/main` @ `8f0be1f`; delta since the plan's `d45a850` is docs/config only.
- Build 0 warnings / 0 errors.
- Tests: 446 Core + 167 Web pass; 3 Playwright skipped (168 Web after the hermeticity test).
- Coverage: Core/Cli/Web 100% lines / 100% branches; `verify: ok`.
- Perf (1M rows): overview 1.1/1.2 ms, coverage 1.3/1.4, entities 1.1/1.4, series 1.1/1.4,
  snapshot 1.0/1.2, freshness 0.9/1.4, lake 0.9/1.0 (p50/p95).
- Slowest classes: `LakeTierTests` 8.9 s, `ImportFromSqliteTests` 7.1 s,
  `PipelineTierTests` 6.7 s, `PipelineJobExecutorTests` 6.2 s.

## Out of scope (this plan)

Unchanged from the source plan: no new data sources/UI frameworks/JS toolchain, no public
contract changes beyond derived analytics, no `sqlite-vec` rebuild, no Bronze/Silver
re-architecture.

## Done (archive)

- UI performance P0/P1, coverage hardening, sprint close-out (previous branches).

## Done (2026-11-30)

- Kilo tracking docs + append-only harness landed (T1). Open perf and simplification
  items recorded in
  `.kilo/work/{OPTIMIZATIONS,SIMPLIFICATIONS,ABSTRACTIONS}.md`.

## Active (2026-11-30) — Repo-wide tracker audit and fix program

Source: `.kilo/plans/1796001351631-repo-wide-tracker-audit-and-fix-program.md`.
Branch: `docs/tracker-audit-2026-11-30` from `origin/main` @ `ba77b655`. Tier: T2 audit,
T3 only for schema/concurrency design decisions.

- Phase 0 baseline: green (473 Core + 170 Web, 3 UI, 100% line/branch, format clean,
  1M-row endpoint p95 1.3-1.7 ms). Recorded in `PROGRESS.md`.
- Phase 1 audit: A1-A14 complete; 81 new tracker entries (66 ISSUES, 6 OPTIMIZATIONS,
  5 SIMPLIFICATIONS, 4 ABSTRACTIONS) with evidence, priority, fix, acceptance, tier.
- Phase 1 deliverable: docs-only Draft PR. Phase 2 fixes follow as stacked Draft PRs in
  priority order (P0/P1 first).

## Active (2026-11-30) — Phase 2 fix execution

Source: `.kilo/plans/1796001351631-repo-wide-tracker-audit-and-fix-program.md`.
Branch: `chore/phase2-preflight` from `origin/main` @
`e6925471432f6dbe642a3b463039e58c0951e22a`. Tier: T2 execution; T3 only for the
schema/concurrency/structural design items named in the plan.

- Phase 1 audit merged: PR #12 at `e692547...` carries the six trackers and 81 findings
  (66 ISS, 6 OPT, 5 SIM, 4 ABS) plus 4 pre-existing open items (aggregation perf, vector
  perf, test polling, Web endpoint split).
- Wave 0 preflight (this branch): fetched `origin/main`, verified six trackers, recorded the
  baseline; docs-only diff.
- Next: Wave 1 P1 data safety — 1.1 `fix/lake-atomicity` (ISS-001, ISS-005), then 1.2-1.6.
