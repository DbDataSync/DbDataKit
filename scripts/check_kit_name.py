#!/usr/bin/env python3
r"""'Kit' is not a name on its own: DbDataKit is the whole suite, `dbdatakit` is the control service's program, `DbDataKit.Jobs` is the job library,
and a bare "kit" leaves the reader guessing which one is meant (docs/architecture.md, "Terms"). This check fails, naming the file and the line, for
any tracked text file that uses "kit" alone as a name, in prose or in code, in any case: a word ("the kit", "Kit's tests"), a part of an id
separated by a dot, a dash, an underscore, a slash or a backslash (`Runner.Kit`, `kit-tests`, `kit_name`, `KIT_DIR`, `Kit\console`, `kit / test`),
or the first or a later part of a camel-case name (`KitEngines`, `kitDir`). Allowed:

  * a kit that says which kit it is: DbDataKit in any spelling (`DbDataKit`, `dbdatakit`, `DBDATAKIT_`) and its short form DbKit (the test
    engines' password `DbKit_Test_Pw1`), Build's agent kit ("agent kit", `agent-kit`, `agent_kit`, `AgentKit`), Slack's Block Kit, WebKit and
    Docker's BuildKit; a longer word (a toolkit, a kitchen, the kits) is not "kit";
  * the names of this check and its baseline (`check_kit_name`, `kit_name_baseline`);
  * the files that name the old ids on purpose and are exempt for good (`EXEMPT_FILES`, `EXEMPT_PREFIXES`): the history files
    (`docs/ci-lessons.md`, `docs/releases.md`, `docs/release-notes-pending.md`, `docs/release-notes/`), the list of remote branches to delete, the
    two pages that state the rule and quote the word (`docs/architecture.md`, the `product-docs` skill), and this check with its test;
  * the files in `scripts/kit_name_baseline.txt`, one `path: count` per line, up to that many occurrences. The baseline only shrinks: a count
    that is higher than what is left, or an entry for a file with none, fails the check, so lower or delete the line.

Write the name meant instead: "the control service" or `console` for the `dbdatakit` service, `DbDataKit.Jobs` (or the class meant) for the job
library, DbDataKit for the suite. Binary files are skipped. Tracked files come from `git ls-files`; a folder that is not a repository is walked.
Run from anywhere: python3 -I scripts/check_kit_name.py [root]
"""
import os
import re
import subprocess
import sys

# "kit" alone: at the start of a word or id part in any case (kit, Kit, KIT, kitDir, KitEngines, KIT_DIR), or a later camel-case part (RunnerKit).
# Not followed by a lower-case letter or a digit, so "kits", "kitchen" and "toolkit" are other words.
BARE = re.compile(r"(?<![A-Za-z0-9])(?:[Kk]it|KIT)(?![a-z0-9])|(?<=[a-z0-9])Kit(?![a-z0-9])")
# The kits that say which kit they are, by the text right before "kit".
NAMED_BEFORE = re.compile(r"(?i:db(?:data)?|agent[ _-]?|block[ _-]?)$|(?:Web|Build)$")
# This check's own names, which other files cite.
OWN_NAMES = re.compile(r"check_kit_name|kit_name_baseline")
BASELINE = "scripts/kit_name_baseline.txt"

# Files that name the old words on purpose and stay so: path (relative, '/') -> why.
EXEMPT_FILES = {
    "docs/ci-lessons.md": "CI lessons quote the errors and names of the day they were learnt",
    "docs/releases.md": "the release history names the libraries of its time",
    "docs/release-notes-pending.md": "release notes: old and new names, on purpose",
    "docs/architecture.md": "its Terms state the rule and quote the word",
    ".claude/skills/product-docs/SKILL.md": "its list of what never goes in quotes the word",
    "scripts/branches-to-delete.txt": "the names of remote branches as they were pushed",
    "scripts/check_kit_name.py": "this script holds the patterns",
    "scripts/tests/test_check_kit_name.py": "the test of this script",
}
# The release notes of past releases.
EXEMPT_PREFIXES = ("docs/release-notes/",)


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


def bare_kits(line):
    """The number of times `line` uses "kit" alone as a name."""
    line = OWN_NAMES.sub(" ", line)
    return sum(1 for m in BARE.finditer(line) if not NAMED_BEFORE.search(line[:m.start()]))


def hits(root):
    """{path: [(line number, shortened line, occurrences)]} for every tracked text file that is not exempt for good."""
    found = {}
    for rel in tracked_files(root):
        if rel in EXEMPT_FILES or rel == BASELINE or rel.startswith(EXEMPT_PREFIXES):
            continue
        try:
            with open(os.path.join(root, rel), "rb") as f:
                data = f.read()
        except OSError:
            continue
        if b"\0" in data:
            continue
        for number, line in enumerate(data.decode("utf-8", "replace").splitlines(), 1):
            count = bare_kits(line)
            if count:
                found.setdefault(rel, []).append((number, line.strip()[:160], count))
    return found


def check(root):
    """Returns (problems, warnings): problems fail the check; warnings are what the baseline still tolerates."""
    baseline = load_baseline(root)
    found = hits(root)
    problems, warnings = [], []
    for rel, lines in sorted(found.items()):
        allowed = baseline.get(rel, 0)
        count = sum(n for _, _, n in lines)
        if allowed == 0:
            for number, text, _ in lines:
                problems.append(f"{rel}:{number}: uses 'kit' alone as a name; name the one meant (the control service, DbDataKit.Jobs, DbDataKit): {text}")
        elif count > allowed:
            problems.append(f"{rel}: {count} occurrences, the baseline allows {allowed}; name the one meant (the control service, DbDataKit.Jobs, DbDataKit)")
        elif count < allowed:
            problems.append(f"{rel}: {count} occurrences left, the baseline says {allowed}; lower it in {BASELINE}")
        else:
            warnings.append(f"{rel}: {count} (baseline)")
    for rel in sorted(set(baseline) - set(found)):
        problems.append(f"{rel}: in {BASELINE} but has no bare 'kit' any more (or is not tracked); delete the line")
    return problems, warnings


def main(argv):
    root = os.path.abspath(argv[1]) if len(argv) > 1 else os.path.abspath(os.path.join(os.path.dirname(__file__), ".."))
    problems, warnings = check(root)
    for w in warnings:
        print(f"warning (baseline): {w}")
    for p in problems:
        print(p)
    print(f"{len(problems)} problem(s)" if problems else "no text uses \"kit\" alone as a name")
    return 1 if problems else 0


if __name__ == "__main__":
    sys.exit(main(sys.argv))
