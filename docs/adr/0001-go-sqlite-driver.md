# ADR 0001: SQLite driver for the Go migration

## Status
Accepted (Phase 0).

## Decision
Use `modernc.org/sqlite` (v1.64.0) with a blank import of
`modernc.org/sqlite/vec`. The `vec` package installs sqlite-vec v0.1.9 through
`sqlite3_auto_extension`, so every connection opened after import has the vec0
module and `vec_*` functions available. No C toolchain, no native extension
load, single static binary.

## Evidence (observed 2026-12-04)
`ECONDATA_SPIKE_DB=/tmp/kilo/spike/econdata.db go test ./internal/store -run TestVectorSpike -v`:

```
vec_version() = v0.1.9
existing vectors = 6052
read existing vector doc_id=1 bytes=3072
knn doc_id=1 distance=0.000000000 similarity=1.000000000
knn doc_id=2752 distance=0.160859451 similarity=0.839140549
knn doc_id=5906 distance=0.161056027 similarity=0.838943973
RETURNING doc_id = 6053
read-only vectors = 6054
VACUUM INTO size = 80625664
```

The test opened a copy of the existing `output/econdata.db`, read the existing
`dbe_embeddings_vec` table (768 float32 = 3072-byte blobs), ran cosine kNN, used
`RETURNING`, opened the file read-only, and used `VACUUM INTO`.

## Consequences
- `ECONDATA_SQLITE_VEC_PATH` remains parsed for compatibility but the embedded
  extension is used; deployments do not need `native/sqlite-vec/`.
- `modernc.org/sqlite.RegisterPageCache` must not be used (auto-extension
  initialises SQLite first).
- Vector blobs are encoded as little-endian float32, matching the .NET
  `DocumentFormatting.EncodeVector` byte-for-byte.
- The CGO fallback (`mattn/go-sqlite3` + `asg017/sqlite-vec-go-bindings/cgo`) is
  not needed and is intentionally not wired.
