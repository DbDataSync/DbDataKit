#!/usr/bin/env python3
r"""A merge whose conflict was left unresolved commits git's markers into the file: a line that starts with seven `<` and a space, or seven `>`
and a space. Nothing else in the repository starts a line so, and a file that holds them reads twice (both sides) or not at all (C#, JSON).
This check fails, naming the file and the line, for every tracked text file with such a line. The middle marker (seven `=`) is left alone:
Markdown underlines a heading with it. Binary files are skipped. Tracked files come from `git ls-files`; a folder that is not a repository is
walked. Resolve the merge: keep each side's entries in a shared file (`docs/release-notes-pending.md`, `docs/ci-lessons.md`), and take the side
the task says in another.
Run from anywhere: python3 -I scripts/check_conflict_markers.py [root]
"""
import os
import re
import subprocess
import sys

# git's start and end markers: seven of the sign, a space, then the side's name (HEAD, origin/dev, a commit)
MARKER = re.compile(r"^(?:<{7}|>{7}) \S")


def tracked_files(root):
    """Relative paths ('/'), from git when `root` is a repository, else by walking it."""
    if os.path.exists(os.path.join(root, ".git")):
        try:
            out = subprocess.run(["git", "-C", root, "ls-files", "-z"], capture_output=True, check=True).stdout.decode("utf-8", "replace")
            return [p for p in out.split("\0") if p]
        except (OSError, subprocess.CalledProcessError):
            pass
    files = []
    for folder, dirs, names in os.walk(root):
        dirs[:] = [d for d in dirs if d != ".git"]
        for name in names:
            files.append(os.path.relpath(os.path.join(folder, name), root).replace(os.sep, "/"))
    return files


def check(root):
    """Every line of a tracked text file that is a conflict marker, as `path:line: ...`."""
    problems = []
    for rel in sorted(tracked_files(root)):
        try:
            with open(os.path.join(root, rel), "rb") as f:
                data = f.read()
        except OSError:
            continue
        if b"\0" in data:
            continue
        for number, line in enumerate(data.decode("utf-8", "replace").splitlines(), 1):
            if MARKER.match(line):
                problems.append(f"{rel}:{number}: a merge's conflict marker was committed; resolve the merge: {line.strip()[:120]}")
    return problems


def main(argv):
    root = os.path.abspath(argv[1]) if len(argv) > 1 else os.path.abspath(os.path.join(os.path.dirname(__file__), ".."))
    problems = check(root)
    for p in problems:
        print(p)
    print(f"{len(problems)} problem(s)" if problems else "no file holds a merge's conflict marker")
    return 1 if problems else 0


if __name__ == "__main__":
    sys.exit(main(sys.argv))
