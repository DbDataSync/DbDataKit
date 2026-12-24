#!/usr/bin/env python3
"""DbDataKit.slnx lists every project in the repository (plan 13, slice F09), and every product's .slnf filter names only projects
that are in it. Shared/DbDataKit.Shared.slnx, the solution the shared libraries' CI job builds and tests, lists every project under
Shared/: a project left out of it is never tested by CI. Run from anywhere: python3 scripts/check_solution.py [root]
"""
import json
import os
import re
import sys

sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))
import repo_files  # noqa: E402


def read(path):
    with open(path, encoding="utf-8") as f:
        return f.read()


def projects(root):
    return [rel for rel in repo_files.list_files(root) if rel.endswith(".csproj")]


def check(root):
    problems = []
    listed = re.findall(r'<Project\s+Path="([^"]+)"', read(os.path.join(root, "DbDataKit.slnx")))
    for path in sorted(set(projects(root)) - set(listed)):
        problems.append(f"DbDataKit.slnx: {path} is not listed")
    for path in sorted(set(listed) - set(projects(root))):
        problems.append(f"DbDataKit.slnx: {path} does not exist")
    for rel in repo_files.list_files(root):
        if rel.endswith(".slnf"):
            solution = json.loads(read(os.path.join(root, rel)))["solution"]
            for path in solution["projects"]:
                if path not in listed:
                    problems.append(f"{rel}: {path} is not in DbDataKit.slnx")
    shared = os.path.join(root, "Shared", "DbDataKit.Shared.slnx")
    if os.path.exists(shared):
        shared_root = os.path.join(root, "Shared")
        in_shared = re.findall(r'<Project\s+Path="([^"]+)"', read(shared))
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
