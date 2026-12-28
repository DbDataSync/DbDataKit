#!/usr/bin/env python3
r"""The old names of a server's configuration folder and of the servers a console joins at its start do not come back.

A server's folder `servers/<instance id>/` of the console's configuration repository is its **configuration folder** (DbDataKit/README.md, "The
servers' configuration"), and the console's `settings.yaml` lists the servers it joins at its start under `setup.servers` (docs/install.md,
"Trusted suite peers the console joins at its start"). The general word "part" named that folder before, and "member" named a server. This check
fails, naming the file, the line and the name to use, for any tracked text file that holds one of the old names (`OLD_NAMES`).

Exempt: the release notes, which name the old and the new on purpose (`docs/release-notes-pending.md`, `docs/release-notes/`, `docs/releases.md`),
the CI lessons, and this check with its test. Binary files are skipped. Files come from `repo_files.list_files`; a folder that is not a repository
is walked.
Run from anywhere: python3 -I scripts/check_config_folder_names.py [root]
"""
import os
import re
import sys

sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))
import repo_files  # noqa: E402

# Each old name, as a pattern, with what to write instead.
OLD_NAMES = [
    (re.compile(r"config-copy:part\b"), "config-copy:folder"),
    (re.compile(r"\bPartSetting\b"), "GroupConfigCopy.FolderSetting"),
    (re.compile(r"(?:\bdistribution|\bparts)\.PartOf\(|\bPartOf\(string instanceId\)"), "ConsoleConfigDistribution.ConfigFolderOf"),
    (re.compile(r"Take its part"), "Take over its configuration"),
    (re.compile(r"\bsetup\.members\b"), "setup.servers"),
    (re.compile(r"\bConsoleSetupMembers"), "ConsoleSetupServers"),
]

EXEMPT_FILES = {
    "docs/release-notes-pending.md",
    "docs/releases.md",
    "docs/ci-lessons.md",
    "scripts/check_config_folder_names.py",
    "scripts/tests/test_check_config_folder_names.py",
}
EXEMPT_PREFIXES = ("docs/release-notes/",)


def check(root):
    """The problems, one line each: `path:line: holds <old>; write <new>`."""
    problems = []
    for rel in repo_files.list_files(root):
        if rel in EXEMPT_FILES or rel.startswith(EXEMPT_PREFIXES):
            continue
        try:
            with open(os.path.join(root, rel), "rb") as f:
                data = f.read()
        except OSError:
            continue
        if b"\0" in data:
            continue
        for number, line in enumerate(data.decode("utf-8", "replace").splitlines(), 1):
            for pattern, new in OLD_NAMES:
                if match := pattern.search(line):
                    problems.append(f"{rel}:{number}: holds the old name '{match.group(0)}'; write {new}")
    return problems


def main(argv):
    root = os.path.abspath(argv[1]) if len(argv) > 1 else os.path.abspath(os.path.join(os.path.dirname(__file__), ".."))
    problems = check(root)
    for p in problems:
        print(p)
    print(f"{len(problems)} problem(s)" if problems else "no old name of a configuration folder or of setup.servers")
    return 1 if problems else 0


if __name__ == "__main__":
    sys.exit(main(sys.argv))
