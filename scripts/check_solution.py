#!/usr/bin/env python3
"""DbDataKit.slnx lists every project in the repository (plan 13, slice F09), and every product's .slnf filter names only projects
that are in it. Shared/DbDataKit.Shared.slnx, the solution the shared libraries' CI job builds and tests, lists every project under
Shared/: a project left out of it is never tested by CI. Run from anywhere: python3 scripts/check_solution.py [root]
"""
import json
import os
import re
import sys

SKIP_DIRS = {"node_modules", "bin", "obj", ".git"}


def walk(root):
    """os.walk without build output and without .claude/worktrees, where agents keep checkouts of other branches."""
    for dirpath, dirnames, names in os.walk(root):
        rel_dir = os.path.relpath(dirpath, root).replace(os.sep, "/")
        dirnames[:] = [d for d in dirnames if d not in SKIP_DIRS and not (rel_dir == ".claude" and d == "worktrees")]
        yield dirpath, dirnames, names


def projects(root):
    for dirpath, dirnames, names in walk(root):
        for name in names:
            if name.endswith(".csproj"):
                yield os.path.relpath(os.path.join(dirpath, name), root).replace(os.sep, "/")


def check(root):
    problems = []
    listed = re.findall(r'<Project\s+Path="([^"]+)"', open(os.path.join(root, "DbDataKit.slnx"), encoding="utf-8").read())
    for path in sorted(set(projects(root)) - set(listed)):
        problems.append(f"DbDataKit.slnx: {path} is not listed")
    for path in sorted(set(listed) - set(projects(root))):
        problems.append(f"DbDataKit.slnx: {path} does not exist")
    for dirpath, dirnames, names in walk(root):
        for name in names:
            if name.endswith(".slnf"):
                full = os.path.join(dirpath, name)
                rel = os.path.relpath(full, root).replace(os.sep, "/")
                solution = json.load(open(full, encoding="utf-8"))["solution"]
                for path in solution["projects"]:
                    if path not in listed:
                        problems.append(f"{rel}: {path} is not in DbDataKit.slnx")
    shared = os.path.join(root, "Shared", "DbDataKit.Shared.slnx")
    if os.path.exists(shared):
        shared_root = os.path.join(root, "Shared")
        in_shared = re.findall(r'<Project\s+Path="([^"]+)"', open(shared, encoding="utf-8").read())
        for path in sorted(set(projects(shared_root)) - set(in_shared)):
            problems.append(f"Shared/DbDataKit.Shared.slnx: {path} is not listed, so the shared libraries' CI job never builds or tests it")
    return problems


def main(argv):
    root = os.path.abspath(argv[1]) if len(argv) > 1 else os.path.abspath(os.path.join(os.path.dirname(__file__), ".."))
    problems = check(root)
    for problem in problems:
        print(problem)
    print(f"{len(problems)} problem(s)" if problems else "DbDataKit.slnx lists every project")
    return 1 if problems else 0


if __name__ == "__main__":
    sys.exit(main(sys.argv))
