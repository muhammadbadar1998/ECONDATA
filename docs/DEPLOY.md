# Deploy and operate

EconData is a localhost, single-user service. Run it as one process (`econdata-web`) with
an optional CLI process (`econdata`) for pipeline jobs, or use the web Runner page.

## Build

```bash
go build ./...                       # verify everything compiles
go build -o /opt/econdata/econdata ./cmd/econdata
go build -o /opt/econdata/econdata-web ./cmd/econdata-web
```

The binaries are static (pure Go). Ship `config/`, `sql/sqlite/schema.sql`, and
`web/templates` + `web/static` alongside them, or run from the repository checkout. The
root is discovered by walking up for `go.mod`; if you deploy outside the repo, keep a
`go.mod` marker (or run from the root).

## First run

```bash
export OUTPUT_DIR=/var/lib/econdata/output
export ECONDATA_LAKE_DIR=/var/lib/econdata/lake
export ECONDATA_LOG_DIR=/var/log/econdata
mkdir -p "$OUTPUT_DIR" "$ECONDATA_LAKE_DIR" "$ECONDATA_LOG_DIR"

/opt/econdata/econdata init-db --db-path "$OUTPUT_DIR/econdata.db"
/opt/econdata/econdata extract --metrics all --db --db-path "$OUTPUT_DIR/econdata.db"
/opt/econdata/econdata check-db --db-path "$OUTPUT_DIR/econdata.db"
```

`extract` skips FRED/EIA metrics with a warning when `FRED_API_KEY` / `EIA_API_KEY` are
unset. `vectorize` and `chat` need Ollama:

```bash
ollama serve
ollama pull nomic-embed-text
ollama pull qwen2.5:7b-instruct
/opt/econdata/econdata vectorize --db-path "$OUTPUT_DIR/econdata.db"
```

## Run the web app

```bash
export ECONDATA_SQLITE_PATH=/var/lib/econdata/output/econdata.db
export urls=http://127.0.0.1:5000
/opt/econdata/econdata-web
```

`urls` / `ASPNETCORE_URLS` are accepted; default is `http://127.0.0.1:5000`. The server
shuts down gracefully on SIGINT/SIGTERM, cancels a running job, and waits for it.

### systemd unit sketch

```ini
[Unit]
Description=EconData
After=network.target

[Service]
User=econdata
WorkingDirectory=/opt/econdata
Environment=OUTPUT_DIR=/var/lib/econdata/output
Environment=ECONDATA_LAKE_DIR=/var/lib/econdata/lake
Environment=ECONDATA_LOG_DIR=/var/log/econdata
Environment=ECONDATA_SQLITE_PATH=/var/lib/econdata/output/econdata.db
Environment=urls=http://127.0.0.1:5000
ExecStart=/opt/econdata/econdata-web
Restart=on-failure
TimeoutStopSec=20

[Install]
WantedBy=multi-user.target
```

## Backup and restore

```bash
# Consistent snapshot while the app is running (VACUUM INTO)
/opt/econdata/econdata backup --db-path "$OUTPUT_DIR/econdata.db" \
  --to /var/backups/econdata-$(date +%F).db
```

Restore by stopping the service, replacing `econdata.db`, and starting it. Remove stale
`-wal`/`-shm` files before restart if you replace the database file manually.

## Logs

With `ECONDATA_LOG_DIR` set, the shared log is `$ECONDATA_LOG_DIR/econdata.txt`. The web
and CLI also write `$OUTPUT_DIR/logs/<basename>_<date>.log` and `$OUTPUT_DIR/<basename>.log`.
Files rotate by size and keep numbered backups. The Runner page keeps the last 500 log
lines in memory with a per-entry sequence and job tag.

## Health and readiness

- `GET /api/overview` returns 200 with counts when the DB exists, 503
  `{"error":"database not initialized"}` otherwise.
- `GET /api/lake/status` and `GET /api/catalog/metrics` work without a DB.
- `econdata doctor` reports runtime/config/database/integrity/schema/vector/lake/Ollama/
  LLM checks and exits non-zero only on blockers.
- `econdata check-db` prints `Database OK (integrity_check=ok; schema_version=2; missing=none).`

## Upgrade

1. Stop the service (or accept a brief restart).
2. Replace the binaries.
3. Start the service. Schema v1 databases are backed up to `<db>.pre-v2.bak` and migrated
   in place on `init-db` / first write.
4. If the vector table exists but the embedding model changed, run
   `econdata vectorize --reembed` (768-dimensional models only).

## Performance harness

```bash
python3 scripts/perf/seed.py --db-path /tmp/econdata-perf.db --observations 100000
ECONDATA_SQLITE_PATH=/tmp/econdata-perf.db bash scripts/perf/measure.sh --label baseline
ECONDATA_SQLITE_PATH=/tmp/econdata-perf.db bash scripts/perf/measure.sh --label baseline --cold
```

The script builds `cmd/econdata-web`, starts it on a free port, and measures the same
endpoint URLs as the historical harness.
