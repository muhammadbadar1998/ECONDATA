#!/usr/bin/env bash
# Browser-level smoke tests for the Go + HTMX host (Playwright 1.65.1).
set -euo pipefail
cd "$(dirname "$0")/.."

work="$(mktemp -d)"
trap 'kill ${server_pid:-0} 2>/dev/null || true; rm -rf "$work"' EXIT

echo "==> installing Playwright 1.65.1"
npm install --prefix "$work/deps" --silent playwright@1.65.1
export NODE_PATH="$work/deps/node_modules"
export PLAYWRIGHT_BROWSERS_PATH="${PLAYWRIGHT_BROWSERS_PATH:-$HOME/.cache/ms-playwright}"

echo "==> building Go server and fixture database"
go build -o "$work/econdata" ./cmd/econdata
go build -o "$work/econdata-web" ./cmd/econdata-web
db="$work/fixture.db"
"$work/econdata" init-db --db-path "$db" >/dev/null
python3 - "$db" <<'PY'
import sqlite3, sys
conn = sqlite3.connect(sys.argv[1])
conn.executescript(open("testdata/fixture.sql", encoding="utf-8").read())
conn.commit()
PY

export OUTPUT_DIR="$work/output" ECONDATA_LAKE_DIR="$work/lake" ECONDATA_LOG_DIR="$work/logs"
mkdir -p "$OUTPUT_DIR" "$ECONDATA_LAKE_DIR" "$ECONDATA_LOG_DIR"
ECONDATA_SQLITE_PATH="$db" urls=http://127.0.0.1:5110 "$work/econdata-web" >"$work/server.log" 2>&1 &
server_pid=$!
for _ in $(seq 1 60); do
  if curl -fsS http://127.0.0.1:5110/api/catalog/metrics >/dev/null 2>&1; then break; fi
  if ! kill -0 "$server_pid" 2>/dev/null; then echo "server exited early" >&2; tail -20 "$work/server.log" >&2; exit 1; fi
  sleep 1
done

echo "==> running browser smoke tests"
ECONDATA_BASE_URL=http://127.0.0.1:5110 node web/tests/ui-smoke.cjs
