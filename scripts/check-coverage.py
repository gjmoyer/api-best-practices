#!/usr/bin/env python3
"""Merge Cobertura reports from the unit and integration suites and gate on
line coverage per assembly.

Usage: scripts/check-coverage.py [--threshold 85] [testresults-dir ...]

Reports under each given TestResults directory (searched recursively for
coverage.cobertura.xml) are unioned per (file, line): a line counts as
covered if any suite hit it. Generated sources (obj/, *.generated.cs) are
excluded. The gate applies to the gateway assemblies; other assemblies
(e.g. the synthetic Upstream.Api stub) are reported for information only.
Exits non-zero when a gated assembly is missing or below the threshold.
"""

import argparse
import sys
import xml.etree.ElementTree as ET
from collections import defaultdict
from pathlib import Path

GATED_ASSEMBLIES = ("Gateway.Api", "Gateway.Core", "Gateway.Infrastructure")


def find_reports(roots):
    reports = []
    for root in roots:
        path = Path(root)
        if path.is_file():
            reports.append(path)
        elif path.is_dir():
            reports.extend(sorted(path.rglob("coverage.cobertura.xml")))
    return reports


def assembly_of(filename):
    """Assembly name from a Cobertura filename.

    Coverlet emits src-relative paths locally ("Gateway.Api/Program.cs")
    but absolute paths on CI runners
    ("home/runner/work/<repo>/<repo>/src/Gateway.Api/Program.cs"), so key
    off the segment following "src" when present.
    """
    parts = [part for part in filename.split("/") if part]
    if "src" in parts:
        index = parts.index("src")
        if index + 1 < len(parts):
            return parts[index + 1]
    return parts[0] if parts else ""


def canonical_filename(filename):
    """Normalize absolute and src-relative paths to the same key.

    Without this, the same file reported as "Gateway.Core/X.cs" by one
    suite and "/home/runner/.../src/Gateway.Core/X.cs" by another would
    be counted twice instead of unioned.
    """
    parts = [part for part in filename.split("/") if part]
    if "src" in parts:
        index = parts.index("src")
        if index + 1 < len(parts):
            return "/".join(parts[index + 1 :])
    return filename


def merge(reports):
    hits = {}
    for report in reports:
        tree = ET.parse(report)
        for cls in tree.getroot().iter("class"):
            filename = (cls.get("filename") or "").replace("\\", "/")
            if "/obj/" in filename or filename.endswith(".generated.cs"):
                continue
            filename = canonical_filename(filename)
            for line in cls.iter("line"):
                key = (filename, int(line.get("number")))
                hits[key] = max(hits.get(key, 0), int(line.get("hits", 0)))
    return hits


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument(
        "roots",
        nargs="*",
        default=[
            "tests/Gateway.UnitTests/TestResults",
            "tests/Gateway.IntegrationTests/TestResults",
        ],
        help="TestResults directories (or report files) to merge.",
    )
    parser.add_argument(
        "--threshold",
        type=float,
        default=85.0,
        help="Minimum line-coverage percentage for each gated assembly.",
    )
    args = parser.parse_args()

    reports = find_reports(args.roots)
    if not reports:
        print("No coverage.cobertura.xml reports found.", file=sys.stderr)
        return 1

    hits = merge(reports)
    by_assembly = defaultdict(lambda: [0, 0])
    for (filename, _), count in hits.items():
        assembly = assembly_of(filename)
        by_assembly[assembly][1] += 1
        by_assembly[assembly][0] += count > 0

    failed = False
    for assembly in sorted(by_assembly):
        covered, total = by_assembly[assembly]
        pct = (covered / total * 100) if total else 100.0
        gated = assembly in GATED_ASSEMBLIES
        print(f"{assembly}: {covered}/{total} lines = {pct:.1f}%")
        if gated and pct < args.threshold:
            print(f"  FAIL: below {args.threshold:.1f}% gate", file=sys.stderr)
            failed = True

    for assembly in GATED_ASSEMBLIES:
        if assembly not in by_assembly:
            print(f"  FAIL: gated assembly {assembly} missing from reports", file=sys.stderr)
            failed = True

    if not failed:
        covered = sum(v[0] for v in by_assembly.values())
        total = sum(v[1] for v in by_assembly.values())
        print(
            f"Coverage gate passed (>= {args.threshold:.1f}% lines for "
            f"{', '.join(GATED_ASSEMBLIES)}); overall {covered}/{total} "
            f"= {covered / total * 100:.1f}% across reported assemblies."
        )
    return 1 if failed else 0


if __name__ == "__main__":
    sys.exit(main())
