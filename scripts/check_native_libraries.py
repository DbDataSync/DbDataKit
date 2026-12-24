#!/usr/bin/env python3
"""No native library is committed: every one the suite uses is fetched and hash-checked against a pin (`scripts/fetch-duckdb.sh` into `.duckdb/`,
`scripts/fetch-polyglot.sh` into `.polyglot/`, `bun.pin`), so a library in the tree is either a stale copy of a fetched one or a binary nobody
reviewed. A copy that reaches `dev` stays in its history, which every clone downloads, until that history is rewritten.

This fails, naming the file, for every tracked file whose name ends `.so` (also `.so.<version>`), `.dll` or `.dylib`, unless ALLOWED lists it
with the reason. Files come from `repo_files.list_files`; a folder that is not a repository is walked.
Remove one with `git rm <file>` before the branch merges, and ignore the folder it came from.
Run from anywhere: python3 -I scripts/check_native_libraries.py [root]
"""
import os
import re
import sys

sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))
from check_env_names import tracked_files  # noqa: E402

# path ('/') -> why it is committed. Empty: no native library is committed.
ALLOWED: dict[str, str] = {}

NATIVE = re.compile(r"\.(?:so(?:\.\d+)*|dll|dylib)$", re.IGNORECASE)


def check(root, allowed=None):
    """Every tracked native library that is not allowed, as `path: ...`."""
    allowed = ALLOWED if allowed is None else allowed
    return [f"{rel}: a native library is committed; the suite fetches its native libraries against a pin (scripts/fetch-*.sh): "
            f"git rm it and ignore its folder, or list it in ALLOWED in scripts/check_native_libraries.py with the reason"
            for rel in sorted(tracked_files(root)) if NATIVE.search(rel) and rel not in allowed]


def main(argv):
    root = os.path.abspath(argv[1]) if len(argv) > 1 else os.path.abspath(os.path.join(os.path.dirname(__file__), ".."))
    problems = check(root)
    for p in problems:
        print(p)
    print(f"{len(problems)} problem(s)" if problems else "no native library is committed")
    return 1 if problems else 0


if __name__ == "__main__":
    sys.exit(main(sys.argv))
