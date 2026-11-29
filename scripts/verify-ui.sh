#!/usr/bin/env bash
# Browser-level UI checks (virtualization, push job updates, lazy/incremental charts).
#
#   bash scripts/verify-ui.sh
#
# Installs Chromium for the pinned Playwright version, builds the app, and runs the
# opt-in Playwright project. The regular `dotnet test EconData.slnx` skips these tests.
set -euo pipefail
cd "$(dirname "$0")/.."

DOTNET="${DOTNET:-dotnet}"
if ! command -v "$DOTNET" >/dev/null 2>&1 && [[ -x "$HOME/.dotnet/dotnet" ]]; then
  DOTNET="$HOME/.dotnet/dotnet"
fi

echo "==> installing Chromium (Playwright 1.65.1)"
if [[ "${GITHUB_ACTIONS:-}" == "true" ]]; then
  npx --yes playwright@1.65.1 install --with-deps chromium
else
  npx --yes playwright@1.65.1 install chromium
fi

echo "==> building"
"$DOTNET" build EconData.slnx

echo "==> running browser tests"
ECONDATA_UI_TESTS=1 "$DOTNET" test tests/EconData.Web.Playwright/EconData.Web.Playwright.csproj
