# Plan — Close all open issues + enforce coverage

Source of record: `.kilo/plans/1795919826299-close-open-issues-and-coverage-plan.md`.
Tier: **T2** (T3 for the host startup seam and coverage analysis).

## Shipped in this plan

- Merged the .NET 11 baseline (PR #1, `8f1b128`) and continued on `main`.
- Closed the remaining defect ledger: D29 migration test, D30 shared DuckDB DDL
  resolution, D32 top-level CLI doc guard, D33 doctor readiness/probe truthfulness,
  D34 paging without `num_found`, D39 token-aware positional rewrite, D40 rebuild/WAL
  runtime tests.
- Host-level strict-`gold` startup test via `WebApplicationFactory` settings.
- Silver `.count` sidecars now actually used (writer/reader key mismatch fixed).
- Coverage: 100% line / 100% branch for Core, CLI, Web; CI enforces it.
- Docs/state reconciled: `ISSUES.md`, `PROGRESS.md`, `CHANGELOG.md`, `.gitignore`.

## Decisions applied

- 1a no browser click-through; WAF page/route coverage only.
- 2a 100% line / >=90% branch, enforced; line exclusions only for defensive branches.
- 3a `auto` remains the shipping default; `gold` documented as production-recommended.
- 4a gold builds reconcile (staged rebuild + atomic swap, stale rows pruned).
- 5a only testability seams; broad decomposition deferred.
- 6a baseline merged first.
- 7a Sprint 4 document ingestion out of scope.

## Out of scope

- Playwright/bUnit click-through; broad decomposition of `GoldTier`, `Builder.razor`,
  `AnalyticsService`, and the CLI switch; Sprint 4 ingestion; flipping the default to
  `gold`; bronze synthesis during backfill; moving embeddings off `sqlite-vec`.

## Done (archive)

- Sprint 3 close-out: serving store, analytics APIs/widgets, import/parity/runbook,
  startup validation — commits `4e6d7cc`, `b5f7128`, `4b7a85f`, `cee6c23`.
- Verification hardening: `verify.sh`, CI, ledger check, doc guards — `9ad44eb`.
- .NET 11 / C# 15 migration + UI verification — `1c0d7b0`, merged as `8f1b128`.
