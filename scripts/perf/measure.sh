#!/usr/bin/env bash
# Measure UI/API latency against a scratch econ data DB.
#
#   python3 scripts/perf/seed.py --db-path /tmp/econdata-perf.db --observations 1000000
#   ECONDATA_SQLITE_PATH=/tmp/econdata-perf.db bash scripts/perf/measure.sh --label baseline
#
# Starts the Web app on a private port, warms each endpoint, then reports p50/p95
# over N curl requests plus the HTML size and dashboard-script references.
set -euo pipefail
cd "$(dirname "$0")/../.."

DOTNET="${DOTNET:-dotnet}"
if ! command -v "$DOTNET" >/dev/null 2>&1 && [[ -x "$HOME/.dotnet/dotnet" ]]; then
  DOTNET="$HOME/.dotnet/dotnet"
fi

LABEL=after
ITERATIONS=20
MODE=warm
PORT="${PORT:-}"
DB="${ECONDATA_SQLITE_PATH:-/tmp/econdata-perf.db}"
while [[ $# -gt 0 ]]; do
  case "$1" in
    --label) LABEL="$2"; shift 2 ;;
    --iterations) ITERATIONS="$2"; shift 2 ;;
    --cold) MODE=cold; shift ;;
    --port) PORT="$2"; shift 2 ;;
    --db) DB="$2"; shift 2 ;;
    *) echo "unknown option: $1" >&2; exit 2 ;;
  esac
done

if [[ ! -f "$DB" ]]; then
  echo "missing perf DB: $DB (run scripts/perf/seed.py first)" >&2
  exit 1
fi

if [[ -z "$PORT" ]]; then
  PORT="$(python3 - <<'PY'
import socket
sock = socket.socket()
sock.bind(("127.0.0.1", 0))
print(sock.getsockname()[1])
sock.close()
PY
)"
fi
if ! python3 - "$PORT" <<'PY'
import socket
import sys

sock = socket.socket()
try:
    sock.bind(("127.0.0.1", int(sys.argv[1])))
except OSError:
    sys.exit(1)
finally:
    sock.close()
PY
then
  echo "port $PORT is already in use; pass --port or unset PORT" >&2
  exit 1
fi

LOG="$(mktemp)"
LAKE_DIR="$(mktemp -d)"
export ECONDATA_SQLITE_PATH="$DB"
export ECONDATA_SERVING_STORE=sqlite
export ECONDATA_LAKE_DIR="$LAKE_DIR/lake"
export ASPNETCORE_URLS="http://127.0.0.1:$PORT"
export ASPNETCORE_ENVIRONMENT=Production

"$DOTNET" run --project src/EconData.Web --configuration Release --no-launch-profile >"$LOG" 2>&1 &
APP_PID=$!
cleanup() {
  kill "$APP_PID" 2>/dev/null || true
  wait "$APP_PID" 2>/dev/null || true
  rm -f "$LOG"
  rm -rf "$LAKE_DIR"
}
trap cleanup EXIT

BASE="http://127.0.0.1:$PORT"
ready=0
for _ in $(seq 1 180); do
  if curl -fsS "$BASE/api/overview" >/dev/null 2>&1; then
    ready=1
    break
  fi
  sleep 1
done
if [[ "$ready" != "1" ]]; then
  echo "app did not become ready; last log lines:" >&2
  tail -40 "$LOG" >&2
  exit 1
fi

measure() {
  local name="$1" url="$2"
  if [[ "$url" != http* ]]; then
    url="$BASE$url"
  fi
  local -a times=()
  curl -fsS "$url" >/dev/null 2>&1 || true
  for i in $(seq 1 "$ITERATIONS"); do
    local request="$url"
    if [[ "$MODE" == cold ]]; then
      if [[ "$request" == *"?"* ]]; then
        request="$request&cachebust=$i-$RANDOM"
      else
        request="$request?cachebust=$i-$RANDOM"
      fi
    fi
    local -a headers=()
    if [[ "$MODE" == cold ]]; then
      headers=(-H 'Cache-Control: no-cache')
    fi
    local t
    t="$(curl -s -o /dev/null -w '%{time_total}' "${headers[@]}" "$request" || echo 0)"
    times+=("$t")
  done
  python3 - "$LABEL" "$name" "$url" "${times[@]}" <<'PY'
import math
import statistics
import sys

label, name, url, *values = sys.argv[1:]
ms = sorted(float(value) * 1000.0 for value in values)
p50 = statistics.median(ms)
p95 = ms[min(len(ms) - 1, math.ceil(0.95 * len(ms)) - 1)] if ms else 0.0
print(f"{label}\t{name:<10}\tp50={p50:7.1f}ms\tp95={p95:7.1f}ms\t{url}")
PY
}

echo "== $LABEL ($MODE) =="
measure overview "/api/overview"
measure coverage "/api/coverage"
measure entities "/api/entities?limit=1000"
measure series "/api/series?entity=E0001&metric=m001"
measure snapshot "/api/snapshot?entity=E0001&metric=m001&limit=10"
measure snapshot_all "/api/snapshot?limit=200"
measure entities_filtered "/api/entities?q=E0001&limit=10"
measure growth "/api/analytics/growth?entity=E0001&metric=m001&periods=10"
measure ranking "/api/analytics/ranking?metric=m001&period=2089-01-01&limit=10"
measure correlation "/api/analytics/correlation?metricA=m001&metricB=m002&period=2089-01-01"
measure freshness "/api/analytics/freshness"
measure lake "/api/lake/status"

overview_html="$(curl -fsS "$BASE/" || true)"
builder_html="$(curl -fsS "$BASE/builder" || true)"
printf 'GET /        bytes=%s dashboard_script_tags=%s\n' \
  "$(printf '%s' "$overview_html" | wc -c | tr -d ' ')" \
  "$(printf '%s' "$overview_html" | grep -o -E '<script[^>]*(echarts|gridstack)[^>]*>' | wc -l | tr -d ' ')"
printf 'GET /builder bytes=%s dashboard_script_tags=%s\n' \
  "$(printf '%s' "$builder_html" | wc -c | tr -d ' ')" \
  "$(printf '%s' "$builder_html" | grep -o -E '<script[^>]*(echarts|gridstack)[^>]*>' | wc -l | tr -d ' ')"
