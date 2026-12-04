#!/usr/bin/env bash
# Go verification gate: formatting, vet, race tests, and both binaries.
set -euo pipefail
cd "$(dirname "$0")/.."

unformatted="$(gofmt -l cmd internal)"
if [[ -n "$unformatted" ]]; then
  echo "gofmt needed:" >&2
  echo "$unformatted" >&2
  exit 1
fi

go vet ./...
go test -race ./...
go build ./...
