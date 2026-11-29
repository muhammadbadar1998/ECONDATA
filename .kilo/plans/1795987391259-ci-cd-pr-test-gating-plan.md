# CI/CD: Run all tests on every PR and enforce them as required checks

**Status:** Complete — local + remote CI verified; main protected
**Tier:** T2 (CI/config + scripts; escalate to T3 only if runner-only failures appear)
**Owner handoff:** implementation-capable agent (`code`)

## Goal

Make every pull request run the full test suite (build, unit + web integration tests,
format, coverage contract, verification-ledger check, and browser/Playwright UI tests in
CI) and **block merge to `main` until those checks are green**. Today the process is split,
partially duplicated, and only advisory.

## Current state (observed)

- `.github/workflows/ci.yml` triggers on `push: [main]` + `pull_request`, runs
  `bash scripts/verify.sh --enforce-coverage` (build + `dotnet test` + coverage + format)
  and `bash scripts/check-ledger.sh`, as a single `verify` job.
- `.github/workflows/pr-check.yml` triggers on `pull_request: [main]` and duplicates a
  subset: `restore/build/format/test` with `--no-build`. This is redundant with `ci.yml`
  and produces a **second, differently-named `verify` check** (both show as `verify`,
  both passing on PR #6) — confusing and racy.
- `scripts/verify-ui.sh` (Playwright/Chromium, `ECONDATA_UI_TESTS=1`) is **not run in CI**;
  browser tests are skipped by `UiFactAttribute` unless that env var is set.
- Coverage enforcement exists (`scripts/coverage.py`: 100% line, ≥90% branch, enforced via
  `--enforce-coverage`) but the report is only printed to the job log; no artifact, no PR
  summary.
- `scripts/check-ledger.sh` enforces `.kilo/plans/*.md` ledgers but is currently a
  **separate step after** the test run; if it fails after verify passes the job still fails,
  which is fine, but it is not its own required check.
- `main` branch has **no protection** (`gh api .../branches/main/protection` → 404); merges
  are not gated. `gh` shows repo `viewerPermission: ADMIN`, so protection can be applied.
- Existing GitHub Actions: `actions/checkout@v4`, `actions/setup-dotnet@v4`
  (`11.0.x` / `global-json-file: global.json`). GitGuardian runs externally and passes.
- `output/coverage/` is gitignored; artifacts must be uploaded, not committed.

## Decision (confirmed with user)

1. **Enforce** CI gates as required status checks on `main` (block merge until green).
2. **Run browser UI tests** (`scripts/verify-ui.sh`) in PR CI as a separate job.

## Design

Consolidate into **one workflow file** (`.github/workflows/ci.yml`) with **named, distinct
jobs** so each becomes an independently required check. Delete `pr-check.yml` (redundant).
Use a `concurrency` group to cancel superseded runs on the same PR. Keep `ci.yml` triggering
on both `pull_request` and `push: [main]` so post-merge main is also verified.

Jobs:

| Job id | Display name | Runs | Becomes required check |
|---|---|---|---|
| `build-test` | `build & test (coverage)` | `bash scripts/verify.sh --enforce-coverage` | yes |
| `format` | `format` | `dotnet build`/`dotnet format --verify-no-changes` (or extract from verify) | yes |
| `ledger` | `verification ledger` | `bash scripts/check-ledger.sh` | yes |
| `ui` | `browser tests (playwright)` | `bash scripts/verify-ui.sh` | yes |

Notes on avoiding duplicate work:
- `verify.sh` already runs build + test + coverage + format in one pass. Splitting `format`
  into its own job means re-running build. **Recommended:** keep `format` inside
  `build-test` (via `verify.sh`) and instead add a thin separate `format` job only if a
  standalone required check is wanted. Simpler and cheaper: **three jobs** —
  `build-test` (build + test + coverage + format, from `verify.sh`), `ledger`, `ui`.
  Make these three required.
- Coverage: after `verify.sh --enforce-coverage`, upload `output/coverage/` via
  `actions/upload-artifact@v4` (`if: always()`) and append `python3 scripts/coverage.py`
  output to `$GITHUB_STEP_SUMMARY` so reviewers see the number in the PR.

`ui` job specifics:
- `actions/setup-dotnet@v4` with `global-json-file: global.json`.
- Node is preinstalled on `ubuntu-latest`; run `bash scripts/verify-ui.sh` which does
  `npx --yes playwright@1.65.1 install chromium` then builds and runs the Playwright project
  with `ECONDATA_UI_TESTS=1`. Upload Playwright traces/screenshots if the project emits them
  (out of scope unless they already exist).
- Browser job is the slowest; do not make other jobs wait on it.

## Deliverables

1. **Single consolidated workflow** — `.github/workflows/ci.yml` with three jobs
   (`build-test`, `ledger`, `ui`), `concurrency` cancel-in-progress keyed on
   `github.workflow` + `github.ref`, `push: [main]` + `pull_request` triggers, explicit
   `permissions: contents: read`.
   *Done when:* PR shows three distinct, individually-passing checks.
2. **Remove redundant workflow** — delete `.github/workflows/pr-check.yml`.
   *Done when:* only one `verify`-style check family appears on a PR; no duplicate checks.
3. **Coverage visibility** — upload `output/coverage/` artifact and write the coverage
   summary to `$GITHUB_STEP_SUMMARY` in `build-test`.
   *Done when:* PR run shows a coverage artifact and the job summary lists per-assembly
   line/branch rates.
4. **Browser tests in CI** — `ui` job runs `scripts/verify-ui.sh`.
   *Done when:* the job runs the 3 `UiFact` tests non-skipped and passes on a clean PR.
5. **Branch protection** — apply required status checks on `main` via `gh api` (documented
   in a runbook section): require `build & test (coverage)`, `verification ledger`,
   `browser tests (playwright)`; require branches up to date; block force-push/deletion;
   require PR review optional (single-dev repo — see Open questions).
   *Done when:* a PR with a red required check cannot be merged; an up-to-date green PR can.
6. **Docs + automation hooks** — update `.kilo/WORKFLOW.md` Phase 5 and `AGENTS.md`
   Quality Checks table to state that all three checks are required and that
   `scripts/verify-ui.sh` runs in CI; add a note that `gh pr checks <n>` must be green
   before reporting done. Update `CHANGELOG.md`.
   *Done when:* docs mirror the workflow; a fresh reader knows the gate set.

## Target files

| Path | Change |
|---|---|
| `.github/workflows/ci.yml` | Rewrite: 3 jobs, concurrency, artifact + step summary, UI job |
| `.github/workflows/pr-check.yml` | Delete |
| `scripts/verify.sh` | No behavior change; optionally emit a coverage line to `$GITHUB_STEP_SUMMARY` when `GITHUB_ACTIONS=true` (or do it inline in the workflow step) |
| `scripts/verify-ui.sh` | Verify it runs headless on CI (Chromium deps); add `--with-deps` to the install step if the runner needs OS libs |
| `docs/DEV_GUIDE.md` (or new `docs/CI.md`) | Document required checks + branch-protection `gh api` command |
| `.kilo/WORKFLOW.md` | Phase 5: all required checks must be green before Draft PR is ready to merge |
| `AGENTS.md` | Quality Checks: note CI runs UI tests and enforces checks |
| `CHANGELOG.md` | Entry under Unreleased: CI now runs full suite incl. browser tests and gates merges |

## Tasks (ordered)

1. Rewrite `.github/workflows/ci.yml`:
   - `name: ci`, `on: { push: { branches: [main] }, pull_request: {} }`
   - `permissions: contents: read`
   - `concurrency: { group: ci-${{ github.workflow }}-${{ github.ref }}, cancel-in-progress: true }`
   - Job `build-test` (`name: build & test (coverage)`): checkout → setup-dotnet →
     `bash scripts/verify.sh --enforce-coverage` → upload coverage artifact (`if: always()`)
     → append `python3 scripts/coverage.py --reports output/coverage` to `$GITHUB_STEP_SUMMARY`.
   - Job `ledger` (`name: verification ledger`): checkout → `bash scripts/check-ledger.sh`.
   - Job `ui` (`name: browser tests (playwright)`): checkout → setup-dotnet →
     `bash scripts/verify-ui.sh`. (Runs in parallel; not `needs:` build-test.)
2. Delete `.github/workflows/pr-check.yml`.
3. Decide whether `verify-ui.sh` needs `playwright install --with-deps chromium` for
   `ubuntu-latest`; add `--with-deps` if the step fails for missing libs. Keep the script the
   single source of truth for the UI gate.
4. Push the branch and observe a PR run: confirm exactly three checks, coverage summary and
   artifact present, UI tests run (not skipped).
5. Apply branch protection (after green run observed). Use `gh api -X PUT` on
   `repos/muhammadbadar1998/ECONDATA/branches/main/protection` with:
   - `required_status_checks`: strict `true`, contexts = the three job `name`s
   - `enforce_admins`: per Open questions (default `false`)
   - `required_pull_request_reviews`: see Open questions (default `null`)
   - `restrictions`: `null`; `allow_force_pushes: false`; `allow_deletions: false`
   - `required_conversation_resolution: true`
   Record the exact command in `docs/CI.md` so it is reproducible/revertible.
6. Update docs (`docs/CI.md` new or `DEV_GUIDE.md` section), `.kilo/WORKFLOW.md` Phase 5,
   `AGENTS.md`, `CHANGELOG.md`.

## Definition of Done

- [x] One workflow (`ci.yml`); `pr-check.yml` removed.
- [x] PR shows exactly `build & test (coverage)`, `verification ledger`,
      `browser tests (playwright)`, all green on the branch.
- [x] Coverage artifact uploaded; job summary shows per-assembly line/branch rates.
- [x] Browser `UiFact` tests execute (not skipped) in the `ui` job.
- [x] `main` protected: required checks block merge; `git push origin main`/force-push
      rejected by protection (verify with a throwaway red PR, then close it).
- [x] Docs + `CHANGELOG.md` updated; `bash scripts/check-ledger.sh` and
      `scripts/verify.sh --enforce-coverage` still pass locally.
- [x] `dotnet format EconData.slnx --verify-no-changes` clean (no C# changed here, but run it).

## UAT (commands)

```bash
# Local parity with CI
bash scripts/verify.sh --enforce-coverage
bash scripts/check-ledger.sh
bash scripts/verify-ui.sh

# After pushing the branch
gh pr checks <n>                         # expect 3 checks, all pass
gh api repos/muhammadbadar1998/ECONDATA/branches/main/protection | jq '.required_status_checks'
# Negative test: push a commit that breaks a test to the PR branch; confirm
# `gh pr merge` / merge button is blocked while the check is red, then revert.
```

## Verification ledger

| Deliverable | Command | Expected | Observed |
|---|---|---|---|
| 1 consolidated workflow | `gh pr checks 7` | 3 distinct checks, all pass | observed: build & test 1m41s pass; verification ledger 4s pass; browser tests 1m33s pass |
| 2 pr-check removed | `git ls-files .github/workflows` | only `ci.yml` | observed: `.github/workflows/ci.yml` |
| 3 coverage visibility | `gh api .../actions/runs/46312428477/artifacts` + job log | coverage artifact + per-assembly summary | observed: artifact `coverage` 237,664 B; `Coverage summary` step; log shows Core/Cli/Web 100.0% lines+branches |
| 4 UI tests in CI | `ui` job log | `UiFact` tests ran, not skipped | observed: `Passed! 3, Skipped: 0` - EconData.Web.Playwright.dll |
| 5 branch protection | `gh api .../branches/main/protection` | required checks listed | observed: strict `true`; contexts = the three check names; `allow_force_pushes`/`allow_deletions` false |
| 5 negative gate | red PR #8 + `gh pr merge 8 --merge` | merge blocked | observed: build & test failed on probe test; merge exited 1 (`not mergeable`); PR closed, branch deleted |
| 6 docs | `bash scripts/check-ledger.sh` | ledger: ok | observed: `ledger: ok (no complete plan has unfilled rows)` |
| local full gate | `bash scripts/verify.sh --enforce-coverage` | build 0 warnings, all tests pass, coverage 100% | observed: 415 + 167 passed, Core/Cli/Web 100% lines+branches, `verify: ok` |
| local UI gate | `bash scripts/verify-ui.sh` | 3 browser tests pass | observed: 3 passed, 0 skipped |

## Risks & mitigations

- **Playwright flakiness** (Blazor circuit timing, `Task.Delay` waits in `UiSmokeTests`):
  runner can be slow. Mitigation: retry-once logic already present; consider a single job
  `retry` step (`nick-fields/retry`) only if flakes persist. Do not disable UI tests to go green.
- **Runner cost/time**: `ui` job is slow; runs in parallel so it does not block others, but
  total PR wall-clock rises. Acceptable per user decision.
- **Coverage flake**: 100% line coverage is strict; a new uncovered line fails CI. That is
  the intent — fix code/tests, do not lower thresholds.
- **`enforce_admins`**: if `true`, even the sole admin is blocked from emergencies. See open
  question.
- **Deleting `pr-check.yml`** removes a check name that may already be required; apply branch
  protection **after** the new workflow is merged/green so required context names exist.

## Out of scope

- New test coverage or new tests themselves (only wiring existing suites into CI).
- OS/version matrix (Windows/macOS), Docker, deployment/CD beyond PR gating.
- Auto-merge, Dependabot, CodeQL/security scans (GitGuardian already external).
- Changing coverage thresholds or exclusions.

## Open questions (with recommended defaults)

1. **`enforce_admins`?** Recommend `false` so you keep a break-glass merge; required checks
   still block normal merges. Set `true` only if you want zero overrides.
2. **Required PR review?** Recommend `null` (none) — single-maintainer repo; required checks
   are the gate. Revisit when a second reviewer exists.
3. **Standalone `format` check vs folded into `build-test`?** Recommend folded (as in
   `verify.sh`) to avoid rebuilding; three required checks total.
