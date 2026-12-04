#!/usr/bin/env python3
"""Report and enforce Go statement coverage from a coverprofile.

Usage:
  go test -count=1 -coverpkg=./internal/... -coverprofile=output/coverage/go.out ./internal/...
  python3 scripts/coverage-go.py --profile output/coverage/go.out --min 90
"""
import argparse
import collections
import sys


def main():
    parser = argparse.ArgumentParser()
    parser.add_argument("--profile", default="output/coverage/go.out")
    parser.add_argument("--min", type=float, default=90.0)
    parser.add_argument("--by-package", action="store_true")
    args = parser.parse_args()

    blocks = {}
    try:
        handle = open(args.profile, encoding="utf-8")
    except OSError as error:
        sys.exit(f"cannot read {args.profile}: {error}")
    with handle:
        for line in handle:
            line = line.strip()
            if not line or line.startswith("mode:"):
                continue
            parts = line.split()
            if len(parts) != 3:
                continue
            block, statements, count = parts
            statements, count = int(statements), int(count)
            if block not in blocks:
                blocks[block] = [statements, count]
            else:
                blocks[block][1] = max(blocks[block][1], count)

    packages = collections.defaultdict(lambda: [0, 0])
    for block, (statements, count) in blocks.items():
        path = block.split(":", 1)[0]
        package = "/".join(path.split("/")[:-1])
        packages[package][0] += statements
        if count > 0:
            packages[package][1] += statements

    total_statements = sum(v[0] for v in packages.values())
    covered = sum(v[1] for v in packages.values())
    percent = 100.0 * covered / total_statements if total_statements else 0.0
    if args.by_package:
        for package, (statements, hit) in sorted(packages.items()):
            pct = 100.0 * hit / statements if statements else 0.0
            print(f"{package:60} {pct:6.1f}%  {hit}/{statements}")
    print(f"total: {covered}/{total_statements} statements = {percent:.1f}% (minimum {args.min:.1f}%)")
    sys.exit(0 if percent >= args.min else 1)


if __name__ == "__main__":
    main()
