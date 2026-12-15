"""Compare two ILVerify 11 text logs without running or approving any assemblies."""
import argparse
from collections import Counter
import json
from pathlib import Path
import re
import sys

# Keep the whole diagnostic after the path, including overload, offset and detail.
ISSUE = re.compile(r"(\[IL\]|\[MD\]): Error \[([^\]]+)\]: \[(.+?\.dll) : (.+)", re.I)
ERRORS = re.compile(r"([1-9]\d*) Error\(s\) Verifying (.+\.dll)", re.I)
CLEAN = re.compile(r"All Classes and Methods in (.+\.dll) Verified\.", re.I)
STATS = re.compile(r"((?:Types|Methods) (?:found|verified)): (\d+)")
STAT_ORDER = ("Types found", "Types verified", "Methods found", "Methods verified")


def read_log(path):
    raw = path.read_bytes()
    return raw.decode("utf-16" if raw.startswith((b"\xff\xfe", b"\xfe\xff")) else "utf-8-sig")


def parse(text):
    declared, paths = {}, {}
    issues = Counter()
    stopped = False
    statistics = {}
    current = None

    def identify(path):
        leaf = re.split(r"[\\/]", path)[-1]
        if paths.setdefault(leaf, path) != path:
            raise ValueError(f"Ambiguous assembly name: {leaf}")
        return leaf

    for line_no, raw in enumerate(text.splitlines(), 1):
        line = raw.strip()
        if not line:
            continue
        if row := STATS.fullmatch(line):
            if current is None or row[1] in statistics.setdefault(current, {}):
                raise ValueError(f"Unexpected statistics at line {line_no}")
            statistics[current][row[1]] = int(row[2])
            continue
        current = None
        if line.startswith("AM230:"):
            stopped = True
            continue
        if line == "Try 'astra-mixin explain AM230 --weaver'." or re.fullmatch(
                r"Wrote \d+ hooks, \d+ interfaces, \d+ overwrites to .+", line):
            continue
        if row := ISSUE.fullmatch(line):
            kind, rule, path, detail = row.groups()
            assembly = identify(path)
            if assembly in declared:
                raise ValueError(f"Diagnostic after summary for {assembly}")
            issues[(assembly, kind, rule, detail)] += 1
            continue
        if row := CLEAN.fullmatch(line):
            name, count = identify(row[1]), 0
        elif row := ERRORS.fullmatch(line):
            name, count = identify(row[2]), int(row[1])
        else:
            raise ValueError(f"Unrecognized verifier output at line {line_no}")
        if name in declared:
            raise ValueError(f"Duplicate summary for {name}")
        declared[name] = count
        current = name

    if not declared or declared.keys() != paths.keys():
        raise ValueError("Missing assembly summaries")
    totals = Counter()
    for (name, *_), count in issues.items():
        totals[name] += count
    if any(totals[name] != n for name, n in declared.items()):
        raise ValueError("Diagnostic count does not match assembly summary")
    if statistics:
        for name in declared:
            row = statistics.get(name, {})
            if tuple(row) != STAT_ORDER or any(row[k+" found"] != row[k+" verified"] for k in ("Types", "Methods")):
                raise ValueError(f"Incomplete verifier statistics for {name}")
    if stopped and not issues:
        raise ValueError("AM230 without identifiable verification errors")
    return declared, issues


def compare(original, staged):
    before, left = parse(original)
    after, right = parse(staged)
    if before.keys() != after.keys():
        different = ", ".join(sorted(before.keys() ^ after.keys()))
        raise ValueError(f"Different assembly sets: {different}")

    def rows(counts):
        return [dict(assembly=name, source=kind, rule=rule, detail=detail, count=count)
                for (name, kind, rule, detail), count in sorted(counts.items())]

    common, added, removed = left & right, right - left, left - right
    return {
        "counts": {"original":sum(left.values()), "staged":sum(right.values()),
                   "matched":sum(common.values()), "added":sum(added.values()), "removed":sum(removed.values())},
        "assemblies": [{"name":name, "original":before[name], "staged":after[name]} for name in sorted(before)],
        "added":rows(added), "removed":rows(removed), "matched":rows(common)
    }


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("original", type=Path, help="ILVerify -c --statistics on all original assemblies")
    parser.add_argument("staged", type=Path, help="same set, output from weave --verify-il or ILVerify")
    parser.add_argument("--json", action="store_true")
    args = parser.parse_args()
    try:
        result = compare(read_log(args.original), read_log(args.staged))
    except (OSError, ValueError) as error:
        print(f"Cannot compare: {error}", file=sys.stderr)
        return 1
    counts = result["counts"]
    if args.json:
        print(json.dumps(result, indent=2))
    else:
        print("original={original} staged={staged} matched={matched} added={added} removed={removed}".format(**counts))
        for row in result["assemblies"]:
            print("{name}: {original} -> {staged}".format(**row))
        for label in ("added", "removed"):
            for row in result[label]:
                print(f"{label} x{row['count']} {row['assembly']} {row['rule']} {row['detail']}")
        if counts["staged"]:
            print("Staged IL still has errors. This comparison cannot approve an export.")
    return 2 if counts["staged"] else 0


if __name__ == "__main__":
    sys.exit(main())
