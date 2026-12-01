# CI and Required Checks

All pull requests run `.github/workflows/ci.yml`. Three jobs are required status checks on
`main`; a PR cannot merge until all three are green. A fourth perf-report job runs with
`continue-on-error: true` and is informational only.

| Check | Job | Command |
|---|---|---|
| `build & test (coverage)` | `build-test` | `bash scripts/verify.sh --enforce-coverage` |
| `verification ledger` | `ledger` | `bash scripts/check-ledger.sh` |
| `browser tests (playwright)` | `ui` | `bash scripts/verify-ui.sh` |
| `perf report (non-blocking)` | `perf` | seeds 100k observations and runs `scripts/perf/measure.sh` (warm), plus `--cold` for uncached API timings |

Each job has a `timeout-minutes` bound (build 30, ledger 5, UI 30, perf 20); the Playwright
cache key hashes `EconData.Web.Playwright.csproj`, the perf job uses an ephemeral free port,
and `verify.sh --uat` removes its scratch directory on exit.

NuGet packages are cached with `actions/cache` keyed on project files/`global.json`; the `ui` job also
caches `~/.cache/ms-playwright`. `build-test` writes the per-assembly coverage table and the
slowest tests (`scripts/test-timing.py`) to the job summary, and uploads `output/coverage/`
plus TRX files under `output/trx/` as the `coverage` artifact. `ui` installs Chromium with OS
dependencies (`playwright install --with-deps`) and runs the `UiFact` tests with
`ECONDATA_UI_TESTS=1`. Runs are cancelled when a newer commit lands on the same ref.

## Local parity

```bash
bash scripts/verify.sh --enforce-coverage
bash scripts/check-ledger.sh
bash scripts/verify-ui.sh
```

## Checking a PR

```bash
gh pr checks <n>
```

All three checks must report success. Individual logs:

```bash
gh run list --branch <branch>
gh run view <run-id> --log
```

## Branch protection

Applied once the new workflow is merged so the required context names exist:

```bash
gh api -X PUT repos/muhammadbadar1998/ECONDATA/branches/main/protection --input - <<'JSON'
{
  "required_status_checks": {
    "strict": true,
    "contexts": [
      "build & test (coverage)",
      "verification ledger",
      "browser tests (playwright)"
    ]
  },
  "enforce_admins": false,
  "required_pull_request_reviews": null,
  "restrictions": null,
  "allow_force_pushes": false,
  "allow_deletions": false,
  "required_conversation_resolution": true
}
JSON
```

`required_pull_request_reviews` and `restrictions` are sent empty (`null`) because this is a
single-maintainer repository; the required checks are the gate. `enforce_admins=false` keeps a
break-glass merge path.

Verify and revert:

```bash
gh api repos/muhammadbadar1998/ECONDATA/branches/main/protection | jq '.required_status_checks'
gh api -X DELETE repos/muhammadbadar1998/ECONDATA/branches/main/protection
```

## Troubleshooting

- **Playwright flakes**: Blazor circuit timing can be slow on runners. The suite retries
  once; do not disable UI tests to get green.
- **Coverage failures**: 100% line coverage is the contract. Add tests or fix the uncovered
  code; do not lower thresholds. `scripts/coverage-exclusions.txt` takes whole-file entries
  only — `path:line` exclusions are rejected. Use a seam/test, or a justified
  `[ExcludeFromCodeCoverage]` for a process-level branch that cannot be raised in-process.
- **Missing check on a PR**: the workflow was likely changed in that PR. The required
  context names must match the job `name` values in `ci.yml`.
