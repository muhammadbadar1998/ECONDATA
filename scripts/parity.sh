#!/usr/bin/env bash
# Compare the Go and .NET read APIs over the same SQLite snapshot.
# Requires the .NET SDK; skips cleanly when dotnet is unavailable.
set -euo pipefail
cd "$(dirname "$0")/.."

export DOTNET_ROOT="${DOTNET_ROOT:-$HOME/.dotnet}"
export PATH="$DOTNET_ROOT:$PATH"
if [[ ! -d src/EconData.Web ]] || ! command -v dotnet >/dev/null 2>&1; then
  echo "reference .NET host not present; skipping parity comparison" >&2
  exit 0
fi
if [[ ! -f output/econdata.db ]]; then
  echo "output/econdata.db not found; run the .NET pipeline first" >&2
  exit 1
fi

work="$(mktemp -d)"
trap 'kill ${go_pid:-0} ${net_pid:-0} 2>/dev/null || true; rm -rf "$work"' EXIT
cp output/econdata.db "$work/parity.db"
export OUTPUT_DIR="$work/output" ECONDATA_LAKE_DIR="$work/lake" ECONDATA_LOG_DIR="$work/logs"
mkdir -p "$OUTPUT_DIR" "$ECONDATA_LAKE_DIR" "$ECONDATA_LOG_DIR"

go build -o "$work/econdata-web" ./cmd/econdata-web
ECONDATA_SQLITE_PATH="$work/parity.db" urls=http://127.0.0.1:5102 "$work/econdata-web" >"$work/go.log" 2>&1 &
go_pid=$!

DotNetPATH="$(command -v dotnet)"
ECONDATA_SQLITE_PATH="$work/parity.db" ASPNETCORE_ENVIRONMENT=Development \
  "$DotNetPATH" run --project src/EconData.Web --urls http://127.0.0.1:5101 >"$work/net.log" 2>&1 &
net_pid=$!

wait_for() {
  local url="$1" name="$2"
  for _ in $(seq 1 120); do
    if curl -fsS "$url" >/dev/null 2>&1; then return 0; fi
    if ! kill -0 "${3}" 2>/dev/null; then echo "$name exited early" >&2; return 1; fi
    sleep 1
  done
  echo "$name did not become ready" >&2
  return 1
}
wait_for "http://127.0.0.1:5102/api/catalog/metrics" "go" "$go_pid"
wait_for "http://127.0.0.1:5101/api/catalog/metrics" ".NET" "$net_pid"

normalize() {
  python3 -c 'import json,sys; print(json.dumps(json.load(sys.stdin), sort_keys=True, separators=(",",":")))'
}

fail=0
compare_json() {
  local path="$1" go_body net_body
  go_body="$(curl -fsS "http://127.0.0.1:5102$path")"
  net_body="$(curl -fsS "http://127.0.0.1:5101$path")"
  if [[ "$(printf '%s' "$go_body" | normalize)" != "$(printf '%s' "$net_body" | normalize)" ]]; then
    echo "MISMATCH $path" >&2
    diff <(printf '%s' "$go_body" | normalize) <(printf '%s' "$net_body" | normalize) | head -20 >&2 || true
    fail=1
  else
    echo "ok $path"
  fi
}
compare_text() {
  local path="$1" go_body net_body
  go_body="$(curl -fsS "http://127.0.0.1:5102$path")"
  net_body="$(curl -fsS "http://127.0.0.1:5101$path")"
  if [[ "$go_body" != "$net_body" ]]; then
    echo "MISMATCH $path (text)" >&2
    diff <(printf '%s' "$go_body") <(printf '%s' "$net_body") | head -20 >&2 || true
    fail=1
  else
    echo "ok $path"
  fi
}

compare_json "/api/overview"
compare_json "/api/coverage"
compare_json "/api/catalog/metrics"
compare_json "/api/series?entity=USA&metric=gdp_usd"
compare_json "/api/snapshot?entity=USA&metric=gdp_usd&limit=10"
compare_json "/api/snapshot?limit=25"
compare_json "/api/entities?q=USA&limit=25"
compare_json "/api/entities?limit=50"
compare_json "/api/runs?limit=10"
compare_json "/api/lake/status"
compare_json "/api/analytics/growth?metric=gdp_usd&entity=USA&kind=yoy&periods=10"
compare_json "/api/analytics/growth?metric=gdp_usd&entity=USA&kind=cagr&periods=10"
compare_json "/api/analytics/ranking?metric=gdp_usd&period=2023-01-01&direction=desc&limit=10"
compare_json "/api/analytics/correlation?metricA=gdp_usd&metricB=population&period=2023-01-01"
compare_json "/api/analytics/freshness"
compare_text "/api/series/export?entity=USA&metric=gdp_usd"

exit "$fail"
