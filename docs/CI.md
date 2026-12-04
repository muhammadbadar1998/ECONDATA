# CI and Required Checks

All pull requests run `.github/workflows/ci.yml`. Three jobs are required status checks on
`main`; a PR cannot merge until all three are green. A fourth perf-report job runs with
`continue-on-error: true` and is informational only.

| Check | Job | Command |
|---|---|---|
| `build & test (coverage)` | `build-test` | `bash scripts/verify-go.sh`, then the coverage gate |
| `verification ledger` | `ledger` | `bash scripts/check-ledger.sh` |
| `browser tests (playwright)` | `ui` | `bash scripts/verify-go-ui.sh` |
| `perf report (non-blocking)` | `perf` | seeds 100k observations and runs `scripts/perf/measure.sh` (warm), plus `--cold` for uncached API timings |

Each job has a `timeout-minutes` bound (build 30, ledger 5, UI 30, perf 20); the Playwright
cache key is pinned to Playwright 1.65.1, the perf job uses an ephemeral free port, and the
UI script removes its scratch directory on exit.

The `build-test` job installs Go from `go.mod`, runs `scripts/verify-go.sh` (gofmt, vet,
`go test -race`, build), then writes a cross-package coverprofile and enforces the coverage
gate:

```bash
mkdir -p output/coverage
go test -count=1 -coverpkg=./internal/... -coverprofile=output/coverage/go.out ./internal/...
python3 scripts/coverage-go.py --profile output/coverage/go.out --min 64 --by-package
```

**Coverage is currently a ratchet at 64% (65% measured).** The retired .NET host enforced 100% line
coverage. The Go port has not reached that yet; the floor must be raised as tests are added
and must never be lowered. See `docs/CUTOVER.md`.

The `ui` job caches `~/.cache/ms-playwright`, installs Chromium with OS dependencies, and
runs the Go browser smoke suite. The `perf` job builds `cmd/econdata-web` and measures the
same endpoint URLs as before.

Runs are cancelled when a newer commit lands on the same ref.

## Local parity

```bash
bash scripts/verify-go.sh
go test -count=1 -coverpkg=./internal/... -coverprofile=output/coverage/go.out ./internal/...
python3 scripts/coverage-go.py --profile output/coverage/go.out --min 64
bash scripts/check-ledger.sh
bash scripts/verify-go-ui.sh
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

The required context names are unchanged from the .NET era, so existing branch protection
continues to work:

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

## Troubleshooting

- **Playwright flakes**: browser timing can be slow on runners. Do not disable UI tests to
  get green; fix the selector or add an explicit wait for the HTMX fragment/job badge.
- **Coverage failures**: the gate is a ratchet. Add tests or raise the floor; never lower
  `--min`. `scripts/coverage-go.py` deduplicates coverprofile blocks and reports
  per-package totals.
- **Missing check on a PR**: the workflow was likely changed in that PR. The required
  context names must match the job `name` values in `ci.yml`.
- **No Ollama / no network**: the unit suites do not need either. State which check could
  not run rather than claiming green.
