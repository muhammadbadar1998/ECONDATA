# Close all open issues, enforce coverage, and ship

Status: **complete**. CI green on `b865188`; 526 tests; coverage 100% line / 100% branch.
Tier: **T2** execution; **T3** only for the host-level startup seam and any coverage gap that cannot be closed without an unjustified exclusion.
Escalation trigger: the second failed verification of the same item, or a defect in the audit that needs a design decision.

## Premise

`feat/net11-csharp15-ui-verification` (commit `1c0d7b0`, pushed but not merged) already implements most of the D01–D40 defect ledger from `.kilo/plans/1794957729968-fix-defects-and-100-coverage-plan.md`: `GoldTier.IsReady`, `GoldRebuilder` staged reconcile, staged `import-from-sqlite`, vector-completeness orphan guard, model-aware `DocHash`, tier flags/counters, growth finiteness, job lifecycle fixes, read-only SQLite, UI seams, and chat fixes.

This plan therefore (a) ships that baseline, (b) **verifies and closes** each ledger row rather than re-implementing it, (c) fixes the confirmed remaining gaps, (d) reaches the agreed coverage contract, and (e) reconciles all work docs. The prior plan is superseded and archived — do not re-run it wholesale.

## Decisions (confirmed)

| # | Decision |
|---|---|
| 1a | No Playwright/bUnit. Keep WAF route/page smoke tests; record browser click-through as an accepted gap with rationale. |
| 2a | Keep 100% included-line / ≥90% branch, enforced in CI; only justified exclusions. |
| 3a | Keep `ECONDATA_SERVING_STORE=auto` as the shipping default; document `gold` as production-recommended. |
| 4a | `build-gold`/`rebuild` are full reconciles (staged rebuild + atomic swap); stale raw/derived rows removed. |
| 5a | Only the testability seams already needed; broad decomposition is a separate follow-up. |
| 6a | Merge `feat/net11-csharp15-ui-verification` to `main` first, then work on `main`. |
| 7a | Sprint 4 document ingestion stays out of scope. |

## Confirmed remaining work

Audit performed during planning; full audit is task A1.

| Item | Evidence | Action |
|---|---|---|
| D29 migration untested | `SchemaInitializer.Migrate` exists; no test references it | Add legacy-DB migration test |
| D30 schema path | `PipelineRunner.DuckDbSchemaPath` still uses parent-of-parent (`PipelineRunner.cs:75-79`) | Fix resolution + tests |
| D32 doc guard partial | `DocCommandTests` only checks `lake <sub>` forms; no top-level command/flag guard | Extend guard, fix docs |
| D33 doctor truthfulness | `DiagnosticsService` still uses `paths.GoldExists`; any LLM ≥400 counts as pass | Use `IsReady`, fail 401/404, tests |
| D34 paging | `DBnomicsExtractor` breaks when `num_found` is absent (`DBnomicsExtractor.cs:69-79`) | Advance by page length + retry/paging tests |
| D39 positional rewrite | `AnalyticsConnection` rewrites by substring replace; no direct test | Direct tests incl. literal/substring collisions |
| D40 runtime edges | WAL handled in `GoldRebuilder`; `computed_at`/`excluded` NULL untested | Double-build and WAL tests |
| Host-level startup | `StartupValidationTests` asserts the constructor, not host startup | WAF `UseSetting` test |
| Doctor implicit gold bootstrap | `extract --gold` ensures schema; doctor only reads | Clarify + readiness-aware reporting |
| Silver full scan | `SilverTier.RowCountsAsync` reads every partition once per status | Accept + document (5a) |
| Browser click-through | No real browser/circuit test | Accept + document (1a) |
| Coverage | Core 92.5% / CLI 71.6% / Web 91.0% lines; CI runs non-enforcing gate | Workstream C |

## Workstream 0 — Ship the baseline (6a)

| # | Task | Done when |
|---|---|---|
| 0.1 | Merge `feat/net11-csharp15-ui-verification` to `main` (PR, green CI); delete no history | `main` contains `1c0d7b0`; CI green on merge SHA |
| 0.2 | On `main`, capture baseline: `bash scripts/verify.sh --coverage`, test counts | Per-assembly line/branch recorded in ledger row 2 |
| 0.3 | Reconcile `.kilo/work/PLAN.md` (archive Sprint 3), `PROGRESS.md`, `ISSUES.md` to branch reality | No stale "open" item that the branch already ships |

## Workstream A — Verify and close D01–D40

**A1. Audit matrix (do this first).** For every D01–D40 row, record: status (`shipped`, `open`, `test gap`), the test/command that proves it, and the observed result. Rows already shipped still need a regression or mutation check before closing; a row with no test is a `test gap`, not `done`. Rows that cannot be reproduced stay open in `ISSUES.md` with the attempted repro (D36, D40 are candidates).

Expected classification from planning (re-verify, do not trust):

- **Verify-and-close (shipped in `1c0d7b0`)**: D01–D28 except D29/D30, D31, D35–D38.
- **Open fixes**: D29, D30, D32, D33, D34, D39.
- **Verify/runtime-test**: D40.

| # | Task | Done when |
|---|---|---|
| A2 | D29: migration test — legacy DB without `tiers_written` gains the column; rerun is idempotent | `--filter "FullyQualifiedName~SchemaInitializer"` passes; test fails if `Migrate` is removed |
| A3 | D30: resolve DuckDB DDL from the supplied schema path's sibling `duckdb/schema.sql` (repo, custom `--schema`, missing sibling) | Failing-first tests for all three layouts |
| A4 | D32: extend `DocCommandTests` to reject unknown top-level commands and flags in README/DEPLOY/CHANGELOG; fix any drift | Bogus `econdata frobnicate` / `--frobnicate` in a fixture doc fails the test |
| A5 | D33: doctor uses `GoldTier.IsReady`; 401/404 LLM probes fail; config/vector/embedder blockers explicit; empty/schema-only gold warns | Fake probes cover 200/401/404; unready gold is not healthy |
| A6 | D34: missing `num_found` advances by page length; retry/backoff, malformed page, multi-page | Fake `HttpMessageHandler` tests; no network |
| A7 | D39: direct `ToPositional` tests — substring parameter names, literal `@x` in SQL, parameter ordering | Tests fail if replacement becomes ordinal-unsafe |
| A8 | D40: double `build-gold` preserves `NOT NULL` fields; stale `.wal` is removed on swap; failure preserves live gold | Tests capture both; mutation check on the swap guard |

## Workstream B — Close open ISSUES rows

| # | Row | Resolution |
|---|---|---|
| B1 | Gold never prunes | Covered by 4a/A1. Add one regression: remove a silver row and a whole metric, rebuild, assert they disappear while the run succeeds. Close. |
| B2 | Silver counts every partition | **Accept + document** (5a): one `RowCountsAsync` pass per status call, revisit if metric count grows substantially. Do not add a sidecar in this plan. |
| B3 | Doctor bootstraps gold implicitly | Covered by A5: doctor is read-only and reports readiness; `lake init`/`extract --gold` are the documented creation paths. Close. |
| B4 | No host-level startup coverage | Add a `WebApplicationFactory` test that overrides `ECONDATA_SERVING_STORE=gold` and `ECONDATA_LAKE_DIR` via `UseSetting` with no gold, and asserts host start fails with the actionable message. No process-env mutation. If the config seam is missing, extract `AppConfig` from `builder.Configuration` (Phase 0.4 seam). |
| B5 | No browser click-through | **Accept + document** (1a): WAF page/route tests + static handler audit cover wiring; real-circuit clicks are a tracked gap. Close as accepted. |
| B6 | Coverage contract unmet | Workstream C. |

Also update `ISSUES.md`: move resolved rows with the commit/test reference; add an "Accepted gaps" section for B2/B5; keep only genuinely open items.

## Workstream C — Coverage close-out (2a)

| # | Task | Done when |
|---|---|---|
| C1 | Baseline: `dotnet test EconData.slnx --collect:"XPlat Code Coverage"`, then `python3 scripts/coverage.py` | Uncovered files/lines listed and recorded |
| C2 | Close gaps by risk: (1) chat/RAG, (2) catalog/vector, (3) lake, (4) analytics/diagnostics, (5) data/transform/config, (6) CLI/pipeline, (7) web services/endpoints | Every included file reaches 100% line |
| C3 | Review `scripts/coverage-exclusions.txt`: one reason per entry; DTOs must be logic-free; no new exclusion without justification | Exclusion audit recorded in the ledger |
| C4 | Mutation checks for absence/no-op guards: `IsReady`, import dry-run, cancel-before-start, orphan-cleanup skip, growth finite, doc guard | Each fails before the fix/passes after, restored clean |
| C5 | CI: switch `.github/workflows/ci.yml` to `bash scripts/verify.sh --enforce-coverage`; keep the ledger check | CI runs the enforcing gate and is green |

## Workstream D — Documentation and repository state

| # | Task | Done when |
|---|---|---|
| D1 | README/DEV_GUIDE: `auto` default, `gold` production-recommended, `--db` = SQLite only; DEPLOY runbook uses `lake ...` and reconcile semantics; CHANGELOG describes reconcile + readiness | `DocCommandTests` passes; no doc claims a non-existent command |
| D2 | `.gitignore`: ignore `output/coverage/`, `output/lake/`, `output/*.duckdb*`, keep the existing CSV/log policy; `output/` no longer appears in `git status` | `git status --short` clean of `output/` |
| D3 | Archive the superseded defect plan; reset `PROGRESS.md` for this plan; record decisions/tier/SHAs | `.kilo/work/*` match reality |

## Target files

| Path | Change |
|---|---|
| `src/EconData.Core/Data/SchemaInitializer.cs` (+ tests) | Migration test; fix only if the test exposes a bug |
| `src/EconData.Core/Cli/PipelineRunner.cs` | `DuckDbSchemaPath` resolution |
| `src/EconData.Core/Extraction/DBnomicsExtractor.cs` | `num_found`-less paging |
| `src/EconData.Core/Diagnostics/DiagnosticsService.cs` | `IsReady`, truthful probes |
| `src/EconData.Core/Analytics/AnalyticsConnection.cs` (+ tests) | `ToPositional` coverage and any collision fix |
| `src/EconData.Core/Lake/{GoldRebuilder,GoldTier}.cs` (+ tests) | Reconcile regression, WAL/NULL edges |
| `src/EconData.Web/Program.cs`, `tests/EconData.Web.Tests/*` | Host config seam + startup test |
| `tests/EconData.Tests/*`, `tests/EconData.Web.Tests/*` | Audit regressions, gap backlog, fakes |
| `scripts/{verify.sh,coverage.py,coverage-exclusions.txt}`, `.github/workflows/ci.yml` | Enforcing gate |
| `README.md`, `CHANGELOG.md`, `docs/{DEPLOY,DEV_GUIDE}.md` | Behavior and coverage policy |
| `.gitignore`, `.kilo/work/{PLAN,PROGRESS,ISSUES}.md`, `.kilo/plans/*` | State reconciliation |

## Definition of Done

- [ ] `main` contains the merged baseline; CI green on the merge SHA.
- [ ] Every D01–D40 row is `fixed` with a proving test/mutation check, or open in `ISSUES.md` with the attempted repro.
- [ ] Every open `ISSUES.md` row is resolved, accepted with rationale, or explicitly out of scope.
- [ ] `bash scripts/verify.sh --enforce-coverage` passes: 100% included-line, ≥90% branch, 0 warnings, format clean.
- [ ] `bash scripts/verify.sh --uat` passes on a populated DB, or is recorded `not run: <reason>` (never green).
- [ ] CI enforces coverage and is green on the pushed SHA; URL recorded.
- [ ] `git status --short` clean (no `output/`); `.kilo/work/*` and `CHANGELOG.md` current.
- [ ] No `TODO` remains in this plan's ledger.

## UAT

Prepend `export PATH="$HOME/.dotnet:$PATH"` if the SDK is not on `PATH`.

```bash
# Gate
bash scripts/verify.sh --enforce-coverage
bash scripts/verify.sh --uat          # needs a populated output/econdata.db

# Strict gold refuses to start without a ready gold
rm -rf /tmp/econdata-uat && mkdir -p /tmp/econdata-uat
export ECONDATA_LAKE_DIR=/tmp/econdata-uat/lake
export ECONDATA_SQLITE_PATH=/tmp/econdata-uat/econdata.db
dotnet run --project src/EconData.Cli -- init-db
ECONDATA_SERVING_STORE=gold dotnet run --project src/EconData.Web   # expect nonzero, actionable message, no listener

# Failed build must not create/capture gold
dotnet run --project src/EconData.Cli -- lake build-gold; echo "exit=$?"   # expect 1
test ! -f /tmp/econdata-uat/lake/gold/econdata.duckdb                     # expect true

# Reconcile path
dotnet run --project src/EconData.Cli -- lake import-from-sqlite --dry-run   # writes nothing
dotnet run --project src/EconData.Cli -- lake import-from-sqlite --write-silver
dotnet run --project src/EconData.Cli -- lake build-gold
dotnet run --project src/EconData.Cli -- lake status                          # gold counts match source

# Doctor on empty gold
dotnet run --project src/EconData.Cli -- doctor                              # gold warns, not healthy

# Web smoke
dotnet run --project src/EconData.Web
curl -s -o /dev/null -w "%{http_code}\n" http://127.0.0.1:5000/api/overview
```

`extract --db`/`--gold` against live DBnomics is out of UAT when offline; record `not run: no network` and rely on fake-source tests.

## Verification ledger

Rows start `TODO`; fill only with observed output. `scripts/check-ledger.sh` skips in-progress plans but fails a completed plan with `TODO` rows.

| # | Deliverable | Command | Expected | Observed |
|---|---|---|---|---|
| 1 | Baseline merged | `git log --oneline main -1` + CI run | merge SHA, CI green | `8f1b128` (PR #1); checks `verify` pass |
| 2 | Baseline coverage | `bash scripts/verify.sh --coverage` | per-assembly line/branch recorded | before: Core 92.5%, CLI 71.6%, Web 95.6%; after: 100%/100% |
| 3 | D01–D40 audit matrix | targeted filters per row | every row classified + evidence | shipped D01–D28/D31/D35–D38 verified by existing suites; D29–D34/D39–D40 fixed + tested |
| 4 | D29 migration | `--filter "FullyQualifiedName~SchemaInitializer"` | legacy DB migrates; mutation fails | 3 passed (legacy add, idempotent, invalid script) |
| 5 | D30 schema path | `--filter "FullyQualifiedName~SchemaPathResolutionTests"` | repo/custom/missing layouts | 5 passed |
| 6 | D32 doc guard | `--filter "FullyQualifiedName~DocCommandTests"` | bogus top-level command/flag fails | passed; guard rejects `frobnicate --nope` |
| 7 | D33 doctor | `--filter "FullyQualifiedName~DiagnosticsService"` | 401/404 fail; unready gold warns | passed (schema-only warn, corrupt gold, missing extension, probe errors) |
| 8 | D34 paging | `--filter "FullyQualifiedName~DBnomicsExtractorTests"` | no-`num_found` advances; retries | passed (multi-page, short page, retry, malformed) |
| 9 | D39 positional rewrite | `--filter "FullyQualifiedName~AnalyticsConnectionTests"` | collisions handled | 9 passed (prefix, literal, comment, cast, sigils) |
| 10 | D40 runtime edges | `--filter "FullyQualifiedName~GoldRebuilder"` | double build; WAL; failure preserves gold | passed (second build + stale WAL, no silver preserves gold) |
| 11 | Host startup | `--filter "FullyQualifiedName~StartupValidation"` | `gold` without gold fails at host start | 3 passed (WAF `UseSetting`) |
| 12 | Reconcile regression | `--filter "FullyQualifiedName~RebuildFromSilver\|FullyQualifiedName~GoldRebuilder"` | removed rows/metrics disappear | passed (stale rows pruned; unknown partition skipped) |
| 13 | Coverage contract | `bash scripts/verify.sh --enforce-coverage` | 100% line, ≥90% branch | `coverage: ok`; Core/Cli/Web 100.0% lines, 100.0% branches; `verify: ok` |
| 14 | UAT | scratch CLI + `verify.sh --uat` | `verify: ok` or named `not run` | init-db ok; build-gold exit 1 and no gold; doctor 7 pass/3 warn; `--uat` not run: `output/econdata.db` has 0 observations |
| 15 | CI | GitHub Actions on pushed SHA | green, coverage enforced | run `46221152681` on `b865188`: success; `--enforce-coverage` gate green |
| 16 | Docs/state | `git status --short`; doc tests | clean; ISSUES/PLAN current | committed in `b403616`/`b865188`; tree clean after docs commit |

## Out of scope

- Playwright/bUnit or real-browser click-through (accepted gap, 1a).
- Broad decomposition of `GoldTier`/`Builder.razor`/`AnalyticsService`/CLI switch (5a).
- Sprint 4 document ingestion (7a); flipping the serving default to `gold` (3a).
- Incremental gold builds; a silver row-count sidecar; new indicators.
- Rebuilding/replacing the vendored `sqlite-vec` extension; cross-platform test execution.

## Risks

- **Coverage theater**: achieve 100% by driving code, not asserting it. Mitigate with C4 mutation checks and behavior assertions for every defect.
- **Stale branch reality**: some "shipped" rows may not actually pass; A1 must run the tests, not read the diff.
- **DuckDB/SQLite parity**: every analytics/lake change needs both engines.
- **Razor extraction drift**: keep components thin; add WAF route smoke for every page.
- **First enforcing CI run**: may expose environment gaps (SDK, sqlite-vec RID); fix forward, do not weaken the gate.
- **Unreproducible rows (D36, D40)**: document the negative result and leave them open rather than claiming a fix.
