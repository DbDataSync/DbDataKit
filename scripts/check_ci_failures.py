#!/usr/bin/env python3
"""The list of open CI failures keeps its shape (docs/ci-failures.md).

docs/ci-failures.md has one table, under "## Open failures", with the columns of COLUMNS. This fails, naming the line, when the table is missing
or its header differs, and when a row's cell does not hold what its column asks:

  First seen     `<YYYY-MM-DD>, <dev, test, or a dependency pull request's branch>, run <run id>`
  Job            one or more job names, each in backticks, as GitHub shows them (`shared / rest`)
  Likely cause   any text, not empty
  Who fixes it   `unassigned`, or the branch in backticks (`backup/ci-47`, `work/batch-3`)
  Fix            `none yet`, or the fix commit (7 to 40 hex characters), with any text after it

scripts/ci_failures.py and scripts/status_page.py read the table with `rows()`.

Run from anywhere: python3 -I scripts/check_ci_failures.py [root]
Design: docs/ci-failures.md
"""
import os
import re
import sys

DOC = "docs/ci-failures.md"
HEADING = "## Open failures"
COLUMNS = ("First seen", "Job", "Likely cause", "Who fixes it", "Fix")
BRANCHES = ("dev", "test")
# The branches of the pull requests that move dependencies: scripts/update_pins.py's and Dependabot's. No worker owns such a pull request, so a
# failure of one is listed under its branch.
PIN_BRANCH = "pins/"
DEPENDENCY_BRANCHES = (PIN_BRANCH, "dependabot/")
DEPENDENCY = r"(?:" + "|".join(DEPENDENCY_BRANCHES) + r")[^\s,`]+"
FIRST_SEEN = re.compile(r"^(\d{4}-\d{2}-\d{2}), (" + "|".join(BRANCHES) + "|" + DEPENDENCY + r"), run (\d+)$")
JOBS = re.compile(r"`([^`]+)`")
OWNER = re.compile(r"^(unassigned|`(?:backup/[a-z0-9-]+-\d+|work/batch-\d+)`)$")
FIX = re.compile(r"^(none yet|[0-9a-f]{7,40}\b.*)$")


def cells(line):
    return [c.strip() for c in line.strip().strip("|").split("|")]


def table(text):
    """(header line number or None, [(line number, cells)]) of the table under HEADING."""
    lines = text.splitlines()
    try:
        start = lines.index(HEADING)
    except ValueError:
        return None, []
    header, rows = None, []
    for number in range(start + 1, len(lines)):
        line = lines[number]
        if re.match(r"#{1,2} ", line):
            break
        if not line.startswith("|"):
            if header is not None and line.strip():
                break
            continue
        if header is None:
            header = number + 1
        elif not line.startswith("| ---"):
            rows.append((number + 1, cells(line)))
    return header, rows


def rows(text):
    """[{column: cell}] of the well-formed rows of the table, with `jobs` (the job names), `date`, `branch`, `run` and `fixed` (a fix
    commit is named) added."""
    _, found = table(text)
    out = []
    for _, row in found:
        if len(row) != len(COLUMNS):
            continue
        entry = dict(zip(COLUMNS, row))
        seen = FIRST_SEEN.match(entry["First seen"])
        entry["jobs"] = JOBS.findall(entry["Job"])
        entry["date"], entry["branch"], entry["run"] = (seen.group(1), seen.group(2), seen.group(3)) if seen else (None, None, None)
        entry["fixed"] = entry["Fix"] != "none yet"
        out.append(entry)
    return out


def problems(text):
    header, found = table(text)
    if header is None:
        return [f"{DOC}: no section '{HEADING}' with the table of open failures"]
    out = []
    lines = text.splitlines()
    if tuple(cells(lines[header - 1])) != COLUMNS:
        out.append(f"{DOC}:{header}: the table's columns are not {' | '.join(COLUMNS)}")
    for number, row in found:
        where = f"{DOC}:{number}"
        if len(row) != len(COLUMNS):
            out.append(f"{where}: {len(row)} cells where the table has {len(COLUMNS)}")
            continue
        seen, job, cause, owner, fix = row
        if not FIRST_SEEN.match(seen):
            out.append(f"{where}: First seen is '{seen}', not '<YYYY-MM-DD>, <{' or '.join(BRANCHES)}, or a pins/ or dependabot/ branch>, "
                       "run <run id>'")
        if not JOBS.findall(job):
            out.append(f"{where}: Job names no job in backticks")
        if not cause:
            out.append(f"{where}: Likely cause is empty; write what is known, or 'not known yet'")
        if not OWNER.match(owner):
            out.append(f"{where}: Who fixes it is '{owner}', not 'unassigned' or a branch in backticks (`backup/<slug>-<n>`, `work/batch-<n>`)")
        if not FIX.match(fix):
            out.append(f"{where}: Fix is '{fix}', not 'none yet' or the fix commit")
    return out


def main(argv):
    root = os.path.abspath(argv[1]) if len(argv) > 1 else os.path.abspath(os.path.join(os.path.dirname(__file__), ".."))
    try:
        with open(os.path.join(root, *DOC.split("/")), encoding="utf-8") as f:
            text = f.read()
    except OSError as error:
        found = [f"{DOC}: cannot be read ({error})"]
    else:
        found = problems(text)
    for p in found:
        print(p)
    print(f"{len(found)} problem(s)" if found else f"check_ci_failures: {DOC} has the shape of the list of open CI failures")
    return 1 if found else 0


if __name__ == "__main__":
    sys.exit(main(sys.argv))
