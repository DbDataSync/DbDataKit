#!/usr/bin/env python3
"""Every web package's tests and type check run in CI.

A package under Shared/web with a `test` or `typecheck` script needs a workflow line that runs it (`npm test -w <name>`,
`npm run typecheck -w <name>`). A `typecheck` also counts as run when the package's `build` script runs `tsc` and a workflow builds the package.

Run from anywhere: python3 scripts/check_web_tests.py [root]
"""
import json
import os
import re
import sys

WEB = "Shared/web"
WORKFLOWS = ".github/workflows"


def check(root):
    text = ""
    folder = os.path.join(root, WORKFLOWS)
    for name in sorted(os.listdir(folder)):
        with open(os.path.join(folder, name), encoding="utf-8") as f:
            text += "".join(line for line in f if not line.lstrip().startswith("#"))

    def runs(command, package):
        return re.search(rf"\bnpm {command} -w {re.escape(package)}(?![\w/-])", text) is not None

    problems = []
    base = os.path.join(root, WEB)
    for package_folder in sorted(os.listdir(base)):
        path = os.path.join(base, package_folder, "package.json")
        if not os.path.isfile(path):
            continue
        with open(path, encoding="utf-8") as f:
            data = json.load(f)
        name, scripts = data["name"], data.get("scripts", {})
        where = f"{WEB}/{package_folder}/package.json"
        if "test" in scripts and not runs("test", name):
            problems.append(f"{where}: no workflow runs `npm test -w {name}`")
        built = re.search(r"\btsc\b", scripts.get("build", "")) and runs("run build", name)
        if "typecheck" in scripts and not built and not runs("run typecheck", name):
            problems.append(f"{where}: no workflow runs `npm run typecheck -w {name}`")
    return problems


def main():
    root = sys.argv[1] if len(sys.argv) > 1 else os.path.join(os.path.dirname(os.path.abspath(__file__)), "..")
    problems = check(root)
    for problem in problems:
        print(problem)
    return 1 if problems else 0


if __name__ == "__main__":
    sys.exit(main())
