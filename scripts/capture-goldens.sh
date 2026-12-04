#!/usr/bin/env bash
# Capture reference JSON/CSV responses from the .NET host against testdata/fixture.sql.
set -euo pipefail
cd "$(dirname "$0")/.."

export DOTNET_ROOT="${DOTNET_ROOT:-$HOME/.dotnet}"
export PATH="$DOTNET_ROOT:$PATH"
if [[ ! -d src/EconData.Web ]] || ! command -v dotnet >/dev/null 2>&1; then
  echo "reference .NET host not present; cannot capture goldens" >&2
  exit 1
fi
if [[ ! -f testdata/fixture.sql ]]; then
  echo "testdata/fixture.sql missing; run scripts/make-fixture.py" >&2
  exit 1
fi

work="$(mktemp -d)"
trap 'kill ${net_pid:-0} 2>/dev/null || true; rm -rf "$work"' EXIT
db="$work/fixture.db"
go build -o "$work/econdata" ./cmd/econdata
"$work/econdata" init-db --db-path "$db" >/dev/null
python3 - "$db" <<'PY'
import sqlite3, sys
conn = sqlite3.connect(sys.argv[1])
conn.executescript(open("testdata/fixture.sql", encoding="utf-8").read())
conn.commit()
PY

export OUTPUT_DIR="$work/output" ECONDATA_LAKE_DIR="$work/lake" ECONDATA_LOG_DIR="$work/logs"
mkdir -p "$OUTPUT_DIR" "$ECONDATA_LAKE_DIR" "$ECONDATA_LOG_DIR"
ECONDATA_SQLITE_PATH="$db" ASPNETCORE_ENVIRONMENT=Development \
  dotnet run --project src/EconData.Web --urls http://127.0.0.1:5104 >"$work/net.log" 2>&1 &
net_pid=$!
for _ in $(seq 1 120); do
  if curl -fsS "http://127.0.0.1:5104/api/catalog/metrics" >/dev/null 2>&1; then break; fi
  if ! kill -0 "$net_pid" 2>/dev/null; then echo "reference host exited early" >&2; tail -20 "$work/net.log" >&2; exit 1; fi
  sleep 1
done

mkdir -p testdata/goldens
capture() {
  local name="$1" path="$2"
  curl -fsS "http://127.0.0.1:5104$path" -o "testdata/goldens/$name"
  echo "captured $name"
}
capture overview.json "/api/overview"
capture coverage.json "/api/coverage"
capture catalog_metrics.json "/api/catalog/metrics"
capture series.json "/api/series?entity=USA&metric=gdp_usd"
capture snapshot.json "/api/snapshot?entity=USA&metric=gdp_usd&limit=10"
capture snapshot_unfiltered.json "/api/snapshot?limit=10"
capture entities.json "/api/entities?q=USA&limit=25"
capture entities_all.json "/api/entities?limit=10"
capture runs.json "/api/runs?limit=10"
capture lake_status.json "/api/lake/status"
capture growth_yoy.json "/api/analytics/growth?metric=gdp_usd&entity=USA&kind=yoy&periods=10"
capture growth_cagr.json "/api/analytics/growth?metric=gdp_usd&entity=USA&kind=cagr&periods=10"
capture ranking.json "/api/analytics/ranking?metric=gdp_usd&period=2023-01-01&direction=desc&limit=10"
capture correlation.json "/api/analytics/correlation?metricA=gdp_usd&metricB=population&period=2023-01-01"
capture freshness.json "/api/analytics/freshness"
capture series.csv "/api/series/export?entity=USA&metric=gdp_usd"
