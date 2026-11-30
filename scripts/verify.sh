#!/usr/bin/env bash
# Canonical quality gate. Run before claiming any item done, and in CI.
#
#   scripts/verify.sh                      build + test + format
#   scripts/verify.sh --coverage           also collect and report coverage
#   scripts/verify.sh --enforce-coverage   fail unless coverage meets the contract
#   scripts/verify.sh --uat                also run the lake status UAT on a scratch lake
#
# The UAT checks that bronze/silver status works and that removed gold commands are gone.
set -euo pipefail

cd "$(dirname "$0")/.."

DOTNET="${DOTNET:-dotnet}"
if ! command -v "$DOTNET" >/dev/null 2>&1 && [[ -x "$HOME/.dotnet/dotnet" ]]; then
  DOTNET="$HOME/.dotnet/dotnet"
fi
UAT=0
COVERAGE=0
ENFORCE=0
for arg in "$@"; do
  case "$arg" in
    --uat) UAT=1 ;;
    --coverage) COVERAGE=1 ;;
    --enforce-coverage) COVERAGE=1; ENFORCE=1 ;;
    *) echo "unknown option: $arg" >&2; exit 2 ;;
  esac
done

echo "==> build"
"$DOTNET" build EconData.slnx

echo "==> test"
if [[ "$COVERAGE" == "1" ]]; then
  rm -rf output/coverage
  "$DOTNET" test EconData.slnx --collect:"XPlat Code Coverage" --logger trx --results-directory output/coverage
  echo "==> coverage"
  if [[ "$ENFORCE" == "1" ]]; then
    python3 scripts/coverage.py --reports output/coverage --enforce
  else
    python3 scripts/coverage.py --reports output/coverage
  fi
else
  "$DOTNET" test EconData.slnx --logger trx --results-directory output/trx
fi

echo "==> format"
"$DOTNET" format EconData.slnx --verify-no-changes

if [[ "$UAT" == "1" ]]; then
  echo "==> uat: lake status (bronze/silver only)"
  work="${ECONDATA_UAT_DIR:-/tmp/econdata-verify}"
  rm -rf "$work"
  trap 'rm -rf "$work"' EXIT
  export ECONDATA_LAKE_DIR="$work/lake"

  "$DOTNET" run --project src/EconData.Cli -- lake status

  if "$DOTNET" run --project src/EconData.Cli -- lake build-gold >/dev/null 2>&1; then
    echo "FAIL: 'lake build-gold' should be removed and exit non-zero" >&2
    exit 1
  fi
  echo "ok: lake status works; removed gold commands exit non-zero"
fi

echo "verify: ok"
