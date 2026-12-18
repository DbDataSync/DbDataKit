#!/usr/bin/env python3
"""Counts the trial's warnings per rule and per project (trial branch only).

Reads codequality-trial/out/warnings.log (written by run.sh) and writes
  codequality-trial/findings.tsv  one line per distinct finding: rule, project, src|tests, file:line:col, message
  codequality-trial/counts.csv    rule, project, src|tests, count
and prints a summary per rule. A finding reported twice for the same project and place (a file built twice) counts once.
"""
import collections
import csv
import os
import re
import sys

HERE = os.path.dirname(os.path.abspath(__file__))
ROOT = os.path.dirname(HERE)
LINE = re.compile(r"^\s*(?P<file>.+?)\((?P<line>\d+),(?P<col>\d+)(?:,\d+,\d+)?\): warning (?P<id>[A-Za-z]+\d+): (?P<msg>.*?)(?: \(https?://[^)]*\))? \[(?P<proj>[^\]]+)\]\s*$")


def main():
    seen = set()
    rows = []
    with open(os.path.join(HERE, "out", "warnings.log"), encoding="utf-8", errors="replace") as f:
        for raw in f:
            m = LINE.match(raw)
            if not m:
                continue
            proj = os.path.splitext(os.path.basename(m["proj"]))[0]
            path = os.path.relpath(m["file"], ROOT) if os.path.isabs(m["file"]) else m["file"]
            key = (m["id"], proj, path, m["line"], m["col"])
            if key in seen:
                continue
            seen.add(key)
            kind = "tests" if "/tests/" in "/" + path or proj.endswith(".Tests") or ".Tests." in proj else "src"
            rows.append((m["id"], proj, kind, f"{path}:{m['line']}:{m['col']}", m["msg"]))
    rows.sort()
    with open(os.path.join(HERE, "findings.tsv"), "w", encoding="utf-8") as f:
        for r in rows:
            f.write("\t".join(r) + "\n")
    counts = collections.Counter((r[0], r[1], r[2]) for r in rows)
    with open(os.path.join(HERE, "counts.csv"), "w", newline="", encoding="utf-8") as f:
        w = csv.writer(f)
        w.writerow(["rule", "project", "kind", "count"])
        for k in sorted(counts):
            w.writerow([*k, counts[k]])
    per_rule = collections.defaultdict(lambda: [0, 0, set()])
    for (rule, proj, kind), n in counts.items():
        per_rule[rule][0 if kind == "src" else 1] += n
        per_rule[rule][2].add(proj)
    print(f"{len(rows)} findings")
    for rule in sorted(per_rule, key=lambda r: -(per_rule[r][0] + per_rule[r][1])):
        s, t, p = per_rule[rule]
        print(f"{rule}\tsrc={s}\ttests={t}\tprojects={len(p)}")
    return 0


if __name__ == "__main__":
    sys.exit(main())
