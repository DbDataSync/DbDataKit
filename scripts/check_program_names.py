#!/usr/bin/env python3
r"""The four services' programs are `dbdatakit-console`, `dbdatakit-gateway`, `dbdatakit-runner` and `dbdatakit-workspace`; `dbdatakit` is the host
service's. This check fails, naming the file and the line, for any tracked text file that still uses an old program name:

  * an old program's file: `dbdatagateway.exe`, `dbdatakit.dll`, `dbdatarunner.deps.json` and the like;
  * an old program typed with one of its commands: `dbdatagateway server run`, `dbdatakit instance add`, `dbdataworkspace --version` (the nouns
    are read from each product's sources by scripts/check_docs_commands.py, with the ones every program has);
  * an old program in a `dist.json` (`"exe": "dbdatarunner"`), an `<AssemblyName>` or a command line's `Program` constant.

The old names stay where they name something that is not the program: the product's id (`dbdatagateway` in `dist/suite.json`, in a join, in a
release tag `dbdatagateway/v...`), the service's name (its systemd unit, its Linux user, `startup-failure-dbdatagateway.txt`), the image names
and the Windows service names. Those are never followed by a command, so they are not hits.

Exempt:
  * for good (`EXEMPT_FILES`, `EXEMPT_PREFIXES`): the history (planning/, the release notes, CHANGELOG.md, docs/ci-lessons.md and
    docs/ci-flakes.md, which quote the failures of their day), the scripts of earlier renames and their tests, this check and its test;
  * a line with the marker `retired-name-ok` on itself or the line above (a test that shows the old name is refused, a release note);
  * the files in `scripts/program_names_baseline.txt`, one `path: count` per line, up to that many hits: files that change only with the
    owner's approval. The baseline only shrinks: a count higher than the file's hits, or a line for a file with none, fails, so lower or delete it.

Binary files are skipped. Tracked files come from `git ls-files`; a folder that is not a repository is walked.
Design: docs/install.md#program-names
Run from anywhere: python3 -I scripts/check_program_names.py [root]
"""
import os
import re
import subprocess
import sys

sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))
import check_docs_commands  # noqa: E402  (the nouns of each program, read from its sources)

# old program -> (new program, the product folder whose sources hold its commands)
RENAMED = {
    "dbdatakit": ("dbdatakit-console", "DbDataKit"),
    "dbdatagateway": ("dbdatakit-gateway", "DbDataGateway"),
    "dbdatarunner": ("dbdatakit-runner", "DbDataRunner"),
    "dbdataworkspace": ("dbdatakit-workspace", "DbDataWorkspace"),
}
# What every program of the suite answers, whatever its sources say.
COMMON_WORDS = ["server", "service", "state", "health", "secret", "cert", "config", "help", "--help", "--version"]
BASELINE = "scripts/program_names_baseline.txt"
OK_MARK = "retired-name-ok"
EXEMPT_FILES = {
    "docs/release-notes-pending.md": "release notes: the old and the new name, on purpose",
    "docs/ci-lessons.md": "CI lessons quote the commands and messages of the day they were learnt",
    "docs/ci-flakes.md": "the flakes quote the jobs and messages of their day",
    "scripts/check_program_names.py": "this script holds the patterns",
    "scripts/tests/test_check_program_names.py": "the test of this script",
}
EXEMPT_PREFIXES = ("planning/", "docs/release-notes/", "scripts/rename_", "scripts/tests/test_rename_")
EXEMPT_NAMES = {"CHANGELOG.md"}

FILE = r"\.(?:exe|dll|pdb|deps\.json|runtimeconfig\.json)\b"
BEFORE = r"(?<![\w@.$-])"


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
        dirs[:] = [d for d in dirs if d not in (".git", "node_modules", "bin", "obj")]
        for name in names:
            files.append(os.path.relpath(os.path.join(folder, name), root).replace(os.sep, "/"))
    return files


def words_of(root, old):
    """The words that make `<old> <word>` a command: the program's nouns from its sources, and the common ones."""
    new, folder = RENAMED[old]
    words = set(COMMON_WORDS)
    if os.path.isdir(os.path.join(root, folder, "src")):
        saved = dict(check_docs_commands.PRODUCTS)
        try:
            check_docs_commands.PRODUCTS[new] = folder
            words |= {c[0] for c in check_docs_commands.commands_of(root, new)}
        finally:
            check_docs_commands.PRODUCTS.clear()
            check_docs_commands.PRODUCTS.update(saved)
    return words


def patterns(root):
    """[(compiled pattern, old program)] of every way an old program is used."""
    found = []
    for old in RENAMED:
        words = "|".join(re.escape(w) for w in sorted(words_of(root, old), key=len, reverse=True))
        found.append((re.compile(BEFORE + re.escape(old) + FILE), old))
        found.append((re.compile(BEFORE + re.escape(old) + r"(?:\.exe)?[ \t]+(?:" + words + r")(?![\w-])"), old))
        found.append((re.compile(r'"exe"\s*:\s*"' + re.escape(old) + r'(?:\.exe)?"'), old))
        found.append((re.compile(r"<AssemblyName>" + re.escape(old) + r"</AssemblyName>"), old))
        found.append((re.compile(r'\bconst\s+string\s+Program\s*=\s*"' + re.escape(old) + '"'), old))
    return found


def load_baseline(root):
    """{path: allowed count}; lines starting with # and blank lines are comments."""
    result = {}
    path = os.path.join(root, BASELINE)
    if not os.path.exists(path):
        return result
    with open(path, encoding="utf-8") as f:
        for number, line in enumerate(f, 1):
            line = line.strip()
            if not line or line.startswith("#"):
                continue
            name, _, count = line.rpartition(":")
            if not name or not count.strip().isdigit():
                raise ValueError(f"{BASELINE}:{number}: expected `path: count`, got `{line}`")
            result[name.strip()] = int(count)
    return result


def exempt(rel):
    return rel in EXEMPT_FILES or rel == BASELINE or rel.startswith(EXEMPT_PREFIXES) or os.path.basename(rel) in EXEMPT_NAMES


def hits(root):
    """{path: [(line number, old program, shortened line)]} for every tracked text file that is not exempt."""
    compiled = patterns(root)
    found = {}
    for rel in tracked_files(root):
        if exempt(rel):
            continue
        try:
            with open(os.path.join(root, rel), "rb") as f:
                data = f.read()
        except OSError:
            continue
        if b"\0" in data or b"dbdata" not in data:
            continue
        lines = data.decode("utf-8", "replace").splitlines()
        for number, line in enumerate(lines, 1):
            if OK_MARK in line or (number > 1 and OK_MARK in lines[number - 2]):
                continue
            for pattern, old in compiled:
                if pattern.search(line):
                    found.setdefault(rel, []).append((number, old, line.strip()[:160]))
                    break
    return found


def check(root):
    """Returns (problems, warnings): problems fail the check; warnings are what the baseline still tolerates."""
    baseline = load_baseline(root)
    found = hits(root)
    problems, warnings = [], []
    for rel, lines in sorted(found.items()):
        allowed = baseline.get(rel, 0)
        if allowed == 0:
            for number, old, text in lines:
                problems.append(f"{rel}:{number}: the program `{old}` is now `{RENAMED[old][0]}`: {text}")
        elif len(lines) > allowed:
            problems.append(f"{rel}: {len(lines)} lines name an old program, the baseline allows {allowed}")
        elif len(lines) < allowed:
            problems.append(f"{rel}: {len(lines)} lines name an old program, the baseline says {allowed}; lower it in {BASELINE}")
        else:
            warnings.append(f"{rel}: {len(lines)} (baseline)")
    for rel in sorted(set(baseline) - set(found)):
        problems.append(f"{rel}: in {BASELINE} but names no old program any more (or is not tracked); delete the line")
    return problems, warnings


def main(argv):
    root = os.path.abspath(argv[1]) if len(argv) > 1 else os.path.abspath(os.path.join(os.path.dirname(__file__), ".."))
    problems, warnings = check(root)
    for w in warnings:
        print(f"warning (baseline): {w}")
    for p in problems:
        print(p)
    print(f"{len(problems)} problem(s)" if problems else "every program of the suite is named dbdatakit-<service>")
    return 1 if problems else 0


if __name__ == "__main__":
    sys.exit(main(sys.argv))
