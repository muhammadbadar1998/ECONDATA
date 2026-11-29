#!/usr/bin/env python3
"""Seed a scratch SQLite database for the EconData UI performance harness.

Creates the schema from sql/sqlite/schema.sql and inserts synthetic entities,
metrics, sources, aliases and a configurable number of observations. The shape
(exactly one source per metric, one alias per entity) keeps the analytics
queries representative without depending on the real DBnomics data.

Usage:
    python3 scripts/perf/seed.py --db-path /tmp/econdata-perf.db --observations 1000000
"""
from __future__ import annotations

import argparse
import math
import sqlite3
import sys
import time
from pathlib import Path

BATCH = 20_000


def parse_args() -> argparse.Namespace:
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--db-path", required=True, help="SQLite file to (re)create")
    parser.add_argument("--observations", type=int, default=1_000_000)
    parser.add_argument("--entities", type=int, default=200)
    parser.add_argument("--metrics", type=int, default=50)
    parser.add_argument("--start-year", type=int, default=1990)
    return parser.parse_args()


def seed(db_path: Path, observations: int, entity_count: int, metric_count: int, start_year: int) -> tuple[int, int]:
    repo_root = Path(__file__).resolve().parents[2]
    schema_path = repo_root / "sql" / "sqlite" / "schema.sql"
    if not schema_path.is_file():
        raise SystemExit(f"schema not found: {schema_path}")

    db_path.parent.mkdir(parents=True, exist_ok=True)
    if db_path.exists():
        db_path.unlink()
    for suffix in ("-wal", "-shm"):
        extra = db_path.with_name(db_path.name + suffix)
        if extra.exists():
            extra.unlink()

    connection = sqlite3.connect(db_path)
    try:
        connection.executescript(schema_path.read_text(encoding="utf-8"))
        connection.execute("PRAGMA journal_mode=WAL")
        connection.execute("PRAGMA synchronous=NORMAL")
        connection.execute("PRAGMA cache_size=-64000")

        with connection:
            connection.executemany(
                "INSERT INTO dbe_entities (entity_id, entity_code, entity_name, entity_type, is_aggregate)"
                " VALUES (?, ?, ?, ?, ?)",
                [(i, f"E{i:04d}", f"Entity {i:04d}", "country", 0) for i in range(1, entity_count + 1)],
            )
            connection.executemany(
                "INSERT INTO dbe_metrics (metric_id, metric_code, metric_name, category, frequency, base_unit)"
                " VALUES (?, ?, ?, ?, ?, ?)",
                [(i, f"m{i:03d}", f"Metric {i:03d}", "historical", "Annual", "USD")
                 for i in range(1, metric_count + 1)],
            )
            connection.executemany(
                "INSERT INTO dbe_sources (source_id, provider, dataset, indicator_code, metric_id, dimension_key, entity_scope)"
                " VALUES (?, ?, ?, ?, ?, ?, ?)",
                [(i, "perf", "synthetic", f"ind{i:03d}", i, "{}", "country")
                 for i in range(1, metric_count + 1)],
            )
            connection.executemany(
                "INSERT INTO dbe_entity_aliases (entity_id, provider, provider_code) VALUES (?, ?, ?)",
                [(i, "perf", f"P{i:04d}") for i in range(1, entity_count + 1)],
            )
            connection.executemany(
                "INSERT INTO dbe_pipeline_runs"
                " (run_timestamp, dag_id, task_id, metrics_extracted, observations_upserted, status, execution_seconds, tiers_written)"
                " VALUES (?, ?, ?, ?, ?, ?, ?, ?)",
                [(f"20{20 + i:02d}-01-01T00:00:00Z", "extract", "load", metric_count, observations,
                  "SUCCESS", 12.5 + i, "sqlite") for i in range(5)],
            )

        series = entity_count * metric_count
        years = max(1, math.ceil(observations / series))
        inserted = 0
        started = time.monotonic()
        batch: list[tuple[int, int, int, str, str, float, float, str, str]] = []
        for metric_id in range(1, metric_count + 1):
            for entity_id in range(1, entity_count + 1):
                for year in range(start_year, start_year + years):
                    value = round(metric_id * 1000 + entity_id * 10 + (year - start_year) * 0.5, 4)
                    batch.append((metric_id, entity_id, metric_id,
                                  f"{year:04d}-01-01", f"{year:04d}-12-31",
                                  value, value, "USD", str(year)))
                    if len(batch) >= BATCH:
                        connection.executemany(
                            "INSERT INTO dbe_observations"
                            " (metric_id, entity_id, source_id, start_date, end_date, val, raw_val, unit, period_str)"
                            " VALUES (?, ?, ?, ?, ?, ?, ?, ?, ?)",
                            batch,
                        )
                        connection.commit()
                        inserted += len(batch)
                        batch.clear()

        if batch:
            connection.executemany(
                "INSERT INTO dbe_observations"
                " (metric_id, entity_id, source_id, start_date, end_date, val, raw_val, unit, period_str)"
                " VALUES (?, ?, ?, ?, ?, ?, ?, ?, ?)",
                batch,
            )
            inserted += len(batch)
            connection.commit()

        derived = []
        for metric_id in range(1, min(metric_count, 5) + 1):
            for entity_id in range(1, min(entity_count, 20) + 1):
                for year in range(start_year, start_year + min(years, 10)):
                    derived.append((metric_id, entity_id, f"{year:04d}-01-01", f"{year:04d}-12-31",
                                    1000.0 + year, "USD", "sum", 5, 5))
        connection.executemany(
            "INSERT INTO dbe_derived_observations"
            " (metric_id, entity_id, start_date, end_date, val, unit, aggregation_method, member_count, covered_count)"
            " VALUES (?, ?, ?, ?, ?, ?, ?, ?, ?)",
            derived,
        )
        connection.commit()
        connection.execute("ANALYZE")
        connection.commit()
        elapsed = time.monotonic() - started
        return inserted, int(elapsed * 1000)
    finally:
        connection.close()


def main() -> int:
    args = parse_args()
    inserted, elapsed_ms = seed(Path(args.db_path), args.observations, args.entities, args.metrics, args.start_year)
    print(f"seeded {inserted} observations into {args.db_path} in {elapsed_ms / 1000:.1f}s")
    return 0


if __name__ == "__main__":
    sys.exit(main())
