#!/usr/bin/env python3
"""One spelling of a run's outcome that is not a plain word: the outcome of a run that completed with failures.

A Runner's API, its operations, its command line, a package manifest's after-run trigger and every screen write that outcome as
`completed_with_failures`. In C# its one definition is `RunOutcomeNames.CompletedWithFailures` in
`Shared/src/DbDataKit.Monitoring/RunOutcomeNames.cs`; in TypeScript it is `COMPLETED_WITH_FAILURES` in `Shared/web/shell/src/runOutcomes.ts`. The
outcome was copied as its own string before (two C# tables, a C# switch, three screens), and once spelt without the underscores, so this check fails,
naming the file, the line and the definition to use, for a string whose whole text is `completed_with_failures` or `completedwithfailures`:

- in a C# string literal of product code (a `.cs` file under a `src` folder, not a test-support project; read as `check_engine_names.py` reads it);
- in a quoted string of a TypeScript file under `Shared/web/<package>/src`, except the tests (`*.test.ts`, `*.test.tsx`).

Tests are not checked: a test may write the word the Runner answers to prove what a screen does with it. The other outcomes (`succeeded`, `failed`,
`stopped`, ...) are plain words other sets use too, so they are not checked here.
Design: docs/code-standards.md
Run from anywhere: python3 -I scripts/check_run_outcome_names.py [root]
"""
import os
import re
import sys

sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))
import check_engine_names  # noqa: E402
import repo_files  # noqa: E402

CSHARP = "Shared/src/DbDataKit.Monitoring/RunOutcomeNames.cs"
WEB = "Shared/web/shell/src/runOutcomes.ts"
WORDS = ("completed_with_failures", "completedwithfailures")
QUOTED = re.compile(r"(['\"`])(" + "|".join(WORDS) + r")\1")


def is_product_csharp(path):
    return path != CSHARP and check_engine_names.is_product_code(path)


def is_product_web(path):
    parts = path.split("/")
    return (path != WEB and len(parts) > 4 and parts[0] == "Shared" and parts[1] == "web" and parts[3] == "src"
            and path.endswith((".ts", ".tsx")) and not path.endswith((".test.ts", ".test.tsx")))


def read(root, path):
    try:
        with open(os.path.join(root, *path.split("/")), encoding="utf-8-sig") as f:
            return f.read()
    except (OSError, UnicodeDecodeError):
        return None


def check(root):
    """Returns the list of problems: `path:line: ...`."""
    problems = []
    for path in sorted(repo_files.list_files(root)):
        if is_product_csharp(path):
            text = read(root, path)
            if text is None or not any(word in text for word in WORDS):
                continue
            for number, value, _, _ in check_engine_names.string_literals(text):
                if value in WORDS:
                    problems.append(f'{path}:{number}: "{value}" spells a run outcome; use RunOutcomeNames.CompletedWithFailures (DbDataKit.Monitoring, {CSHARP})')
        elif is_product_web(path):
            text = read(root, path)
            if text is None:
                continue
            for number, line in enumerate(text.splitlines(), 1):
                for m in QUOTED.finditer(line):
                    problems.append(f"{path}:{number}: {m.group(0)} spells a run outcome; use COMPLETED_WITH_FAILURES from @dbdatakit/shell ({WEB})")
    return problems


def main(argv):
    root = os.path.abspath(argv[1]) if len(argv) > 1 else os.path.abspath(os.path.join(os.path.dirname(__file__), ".."))
    problems = check(root)
    for p in problems:
        print(p)
    print(f"{len(problems)} problem(s)" if problems else "the outcome completed_with_failures is spelt only in its definitions")
    return 1 if problems else 0


if __name__ == "__main__":
    sys.exit(main(sys.argv))
