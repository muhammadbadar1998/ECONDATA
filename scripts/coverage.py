#!/usr/bin/env python3
"""Merge coverlet Cobertura reports and enforce the coverage contract.

Rules:
  * 100% line coverage for every hand-written C# file that is not excluded.
  * >=90% branch coverage per assembly, measured over included files only.
  * Generated code, Razor output, vendored assets and logic-free DTO files are
    excluded from scripts/coverage-exclusions.txt with a reason.
"""
from __future__ import annotations

import argparse
import fnmatch
import glob
import os
import re
import sys
import xml.etree.ElementTree as ET
from collections import defaultdict

ASSEMBLIES = ("EconData.Core", "EconData.Cli", "EconData.Web")


LINE_EXCLUSION = re.compile(r"^(?P<path>.+\.cs):(?P<start>\d+)(?:-(?P<end>\d+))?$")


def load_exclusions(path: str) -> tuple[list[str], dict[str, set[int]]]:
    """Return whole-file glob patterns plus per-line exclusions (path:line[-line])."""
    patterns: list[str] = []
    line_exclusions: dict[str, set[int]] = {}
    if not os.path.exists(path):
        return patterns, line_exclusions
    with open(path, encoding="utf-8") as handle:
        for line in handle:
            line = line.strip()
            if not line or line.startswith("#"):
                continue
            entry = line.split("#", 1)[0].strip()
            if not entry:
                continue
            match = LINE_EXCLUSION.match(entry)
            if match:
                start = int(match.group("start"))
                end = int(match.group("end") or start)
                line_exclusions.setdefault(match.group("path"), set()).update(
                    range(start, end + 1)
                )
            else:
                patterns.append(entry)
    return patterns, line_exclusions


def normalize(filename: str, repo_root: str) -> str:
    path = filename.replace("\\", "/")
    if os.path.isabs(path):
        path = os.path.relpath(path, repo_root)
    path = path.removeprefix("./")
    if path.startswith(repo_root + "/"):
        path = path[len(repo_root) + 1 :]
    for assembly in ASSEMBLIES:
        if path.startswith(assembly + "/"):
            path = "src/" + path
            break
    return path


def excluded(path: str, patterns: list[str]) -> bool:
    return any(fnmatch.fnmatch(path, pattern) for pattern in patterns)


def merge(reports: list[str], repo_root: str, patterns: list[str]):
    lines: dict[str, dict[int, int]] = defaultdict(dict)
    branches: dict[str, dict[int, tuple[int, int]]] = defaultdict(dict)
    for report in reports:
        root = ET.parse(report).getroot()
        for cls in root.findall(".//class"):
            filename = cls.get("filename") or ""
            if not filename:
                continue
            path = normalize(filename, repo_root)
            if excluded(path, patterns):
                continue
            for line in cls.findall("./lines/line"):
                number = int(line.get("number", "0"))
                hits = int(line.get("hits", "0"))
                previous = lines[path].get(number, 0)
                lines[path][number] = max(previous, hits)
                condition = line.get("condition-coverage")
                if line.get("branch") == "true" and condition and "(" in condition:
                    covered, total = condition.split("(")[1].split(")")[0].split("/")
                    old = branches[path].get(number, (0, int(total)))
                    branches[path][number] = (max(old[0], int(covered)), int(total))
    return lines, branches


def assembly_of(path: str) -> str | None:
    for assembly in ASSEMBLIES:
        if path.startswith(f"src/{assembly}/"):
            return assembly
    return None


def main() -> int:
    parser = argparse.ArgumentParser()
    parser.add_argument("--reports", default="output/coverage")
    parser.add_argument("--repo-root", default=os.getcwd())
    parser.add_argument("--exclusions", default="scripts/coverage-exclusions.txt")
    parser.add_argument("--min-line", type=float, default=100.0)
    parser.add_argument("--min-branch", type=float, default=90.0)
    parser.add_argument("--enforce", action="store_true")
    parser.add_argument("--show-uncovered", type=int, default=40)
    args = parser.parse_args()

    reports = sorted(glob.glob(os.path.join(args.reports, "**", "coverage.cobertura.xml"), recursive=True))
    if not reports:
        print(f"coverage: no Cobertura reports under {args.reports}", file=sys.stderr)
        return 2

    patterns, line_exclusions = load_exclusions(args.exclusions)
    lines, branches = merge(reports, args.repo_root, patterns)
    for path, numbers in line_exclusions.items():
        for number in numbers:
            lines.get(path, {}).pop(number, None)
            branches.get(path, {}).pop(number, None)
        if path in lines and not lines[path]:
            del lines[path]

    assembly_stats: dict[str, list[int]] = {assembly: [0, 0, 0, 0] for assembly in ASSEMBLIES}
    failures: list[str] = []
    for path in sorted(lines):
        assembly = assembly_of(path)
        if assembly is None:
            continue
        covered = sum(1 for hits in lines[path].values() if hits > 0)
        total = len(lines[path])
        assembly_stats[assembly][0] += covered
        assembly_stats[assembly][1] += total
        branch_covered = sum(covered for covered, _ in branches[path].values())
        branch_total = sum(total for _, total in branches[path].values())
        assembly_stats[assembly][2] += branch_covered
        assembly_stats[assembly][3] += branch_total

        line_rate = 100.0 * covered / total if total else 100.0
        if line_rate < args.min_line:
            missing = sorted(number for number, hits in lines[path].items() if hits == 0)
            failures.append(f"{path}: {line_rate:.1f}% lines ({len(missing)} uncovered)")
            shown = missing[: args.show_uncovered]
            if shown:
                failures.append("    lines: " + ", ".join(str(n) for n in shown)
                                + ("..." if len(missing) > len(shown) else ""))

    print("coverage by assembly")
    for assembly in ASSEMBLIES:
        covered, total, branch_covered, branch_total = assembly_stats[assembly]
        if total == 0:
            print(f"  {assembly:16} no included files")
            if args.enforce:
                failures.append(f"{assembly}: no included files (assembly not exercised)")
            continue
        line_rate = 100.0 * covered / total
        branch_rate = 100.0 * branch_covered / branch_total if branch_total else 100.0
        print(f"  {assembly:16} lines {covered}/{total} ({line_rate:.1f}%)  "
              f"branches {branch_rate:.1f}%")
        if branch_rate < args.min_branch:
            failures.append(f"{assembly}: branch coverage {branch_rate:.1f}% < {args.min_branch:.0f}%")

    if failures:
        print("\ncoverage failures")
        for failure in failures:
            print("  " + failure)
        return 1 if args.enforce else 0

    print("\ncoverage: ok")
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
