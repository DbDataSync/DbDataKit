#!/usr/bin/env python3
"""The CI docs name every workflow that exists (docs/ci-lessons.md, "The workflows").

The table under "### The workflows" in docs/ci-lessons.md lists each file of `.github/workflows/` with when it starts and what it does, by tier.
This fails, naming the file, when a workflow file is not named there (as `` `name.yml` ``), and when the table names a workflow file that is gone,
so the table changes in the commit that adds, renames or deletes a workflow.

Run from anywhere: python3 -I scripts/check_workflow_list.py [root]
Design: docs/ci-lessons.md#the-workflows
"""
import os
import re
import sys

DOC = "docs/ci-lessons.md"
HEADING = "### The workflows"
WORKFLOWS = ".github/workflows"
NAMED = re.compile(r"`([A-Za-z0-9_.-]+\.ya?ml)`")


def section(text):
    """The text of the section under HEADING, up to the next heading of its level or above; None without one."""
    lines = text.splitlines()
    try:
        start = lines.index(HEADING)
    except ValueError:
        return None
    end = next((i for i in range(start + 1, len(lines)) if re.match(r"#{1,3} ", lines[i])), len(lines))
    return "\n".join(lines[start + 1:end])


def check(root):
    folder = os.path.join(root, *WORKFLOWS.split("/"))
    files = sorted(f for f in os.listdir(folder) if f.endswith((".yml", ".yaml"))) if os.path.isdir(folder) else []
    try:
        with open(os.path.join(root, *DOC.split("/")), encoding="utf-8") as f:
            text = section(f.read())
    except OSError:
        text = None
    if text is None:
        return [f"{DOC}: no section '{HEADING}', which lists every workflow of {WORKFLOWS}"]
    named = set(NAMED.findall(text))
    problems = [f"{WORKFLOWS}/{f}: not in the table '{HEADING}' of {DOC}; add a row (when it starts, what it does)" for f in files if f not in named]
    problems += [f"{DOC}: the table '{HEADING}' names {f}, which is not in {WORKFLOWS}; remove or rename it" for f in sorted(named - set(files))]
    return problems


def main(argv):
    root = os.path.abspath(argv[1]) if len(argv) > 1 else os.path.abspath(os.path.join(os.path.dirname(__file__), ".."))
    problems = check(root)
    for p in problems:
        print(p)
    print(f"{len(problems)} problem(s)" if problems else "check_workflow_list: the CI docs name every workflow")
    return 1 if problems else 0


if __name__ == "__main__":
    sys.exit(main(sys.argv))
