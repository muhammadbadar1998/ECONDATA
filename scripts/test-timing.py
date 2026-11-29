#!/usr/bin/env python3
"""Summarize one or more Visual Studio TRX files.

Reports per-run totals plus the slowest tests and classes so test-suite work can be
measured before and after a change instead of guessed at.

Usage:
    python3 scripts/test-timing.py /tmp/kilo/trx
    python3 scripts/test-timing.py baseline.trx after.trx --top 15
"""
from __future__ import annotations

import argparse
import sys
import xml.etree.ElementTree as ET
from collections import defaultdict
from pathlib import Path

NS = {"t": "http://microsoft.com/schemas/VisualStudio/TeamTest/2010"}


def parse_duration(value: str | None) -> float:
    if not value:
        return 0.0
    hours, minutes, seconds = value.split(":")
    return int(hours) * 3600 + int(minutes) * 60 + float(seconds)


def collect(paths: list[str]) -> list[Path]:
    files: list[Path] = []
    for raw in paths:
        path = Path(raw)
        if path.is_dir():
            files.extend(sorted(path.glob("*.trx")))
        elif path.is_file():
            files.append(path)
        else:
            raise SystemExit(f"not found: {path}")
    if not files:
        raise SystemExit("no .trx files found")
    return files


def summarize(path: Path, top: int) -> bool:
    root = ET.parse(path).getroot()
    counters = root.find("t:ResultSummary/t:Counters", NS)
    if counters is None:
        raise SystemExit(f"no counters in {path}")

    durations: dict[str, float] = {}
    classes: defaultdict[str, float] = defaultdict(float)
    failures = 0
    for result in root.findall("t:Results/t:UnitTestResult", NS):
        name = result.get("testName", "?")
        seconds = parse_duration(result.get("duration"))
        durations[name] = seconds
        classes[name.rsplit(".", 1)[0]] += seconds
        if result.get("outcome") == "Failed":
            failures += 1

    total = 0.0
    times = root.find("t:Times", NS)
    if times is not None and times.get("start") and times.get("finish"):
        from datetime import datetime

        start = datetime.fromisoformat(times.get("start"))
        finish = datetime.fromisoformat(times.get("finish"))
        total = (finish - start).total_seconds()

    print(f"== {path.name} ==")
    print(
        "  total={:.1f}s tests={} passed={} failed={} skipped={}".format(
            total,
            counters.get("total"),
            counters.get("passed"),
            counters.get("failed"),
            counters.get("notExecuted"),
        )
    )

    print(f"  slowest tests ({min(top, len(durations))}):")
    for name, seconds in sorted(durations.items(), key=lambda item: item[1], reverse=True)[:top]:
        print(f"    {seconds * 1000.0:9.1f}ms  {name}")

    print(f"  slowest classes ({min(top, len(classes))}):")
    for name, seconds in sorted(classes.items(), key=lambda item: item[1], reverse=True)[:top]:
        print(f"    {seconds * 1000.0:9.1f}ms  {name}")
    return failures > 0


def main() -> int:
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("paths", nargs="+", help="TRX files or directories")
    parser.add_argument("--top", type=int, default=10)
    args = parser.parse_args()

    failed = False
    for path in collect(args.paths):
        failed |= summarize(path, args.top)
    return 1 if failed else 0


if __name__ == "__main__":
    sys.exit(main())
