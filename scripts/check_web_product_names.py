#!/usr/bin/env python3
"""The screens and their tests name the suite's products through one definition, `PRODUCT` in Shared/web/shell/src/products.ts.

A product name written as a quoted string of its own ('dbdatakit-runner', "dbdatakit-gateway") in a TypeScript file of a web package
(Shared/web/<package>/src) or of the console's browser tests (DbDataKit/tests/DbDataKit.Server.Web.Tests) is a second copy of that definition:
this check fails, naming the file, the line and the constant to use instead. A name inside longer text (a command line in a message) and a name in
backticks (a comment that names the program) are not hits.
Design: docs/code-standards.md
Run from anywhere: python3 scripts/check_web_product_names.py [root]
"""
import os
import re
import sys

sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))
import repo_files  # noqa: E402

DEFINITION = "Shared/web/shell/src/products.ts"
CONSTANTS = {"console": "console", "gateway": "gateway", "runner": "runner", "workspace": "workspace", "proxy-x64": "proxyX64", "proxy-x32": "proxyX32"}
QUOTED = re.compile(r"(['\"])dbdatakit-(" + "|".join(re.escape(k) for k in CONSTANTS) + r")\1")
SKIP_DIRS = {"dist", "test-results", "playwright-report"}  # besides the folders repo_files never enters


def files(root):
    web = os.path.join(root, "Shared", "web")
    starts = [os.path.join(web, name, "src") for name in sorted(os.listdir(web))] if os.path.isdir(web) else []
    starts.append(os.path.join(root, "DbDataKit", "tests", "DbDataKit.Server.Web.Tests"))
    for start in starts:
        for dirpath, _dirnames, names in repo_files.walk(start, skip=SKIP_DIRS):
            for name in names:
                if name.endswith((".ts", ".tsx", ".mts")):
                    yield os.path.join(dirpath, name)


def check(root):
    problems = []
    for path in files(root):
        rel = os.path.relpath(path, root).replace(os.sep, "/")
        if rel == DEFINITION:
            continue
        with open(path, encoding="utf-8") as f:
            for number, line in enumerate(f, 1):
                for m in QUOTED.finditer(line):
                    problems.append(f"{rel}:{number}: {m.group(0)} is a product name; use PRODUCT.{CONSTANTS[m.group(2)]} from @dbdatakit/shell ({DEFINITION})")
    return problems


def main():
    root = sys.argv[1] if len(sys.argv) > 1 else os.path.dirname(os.path.dirname(os.path.abspath(__file__)))
    problems = check(root)
    for p in problems:
        print(p)
    if problems:
        print(f"{len(problems)} product name(s) written out; the screens name products through {DEFINITION}")
        return 1
    print("the screens and their tests name the products through one definition")
    return 0


if __name__ == "__main__":
    sys.exit(main())
