#!/usr/bin/env python3
"""Tests reach their state databases through the test state library, never through a provider's types.

A test database is made, named, reached and dropped by `DbDataKit.Testing.State` (`Shared/src/DbDataKit.Testing.State/README.md`), so the
same test runs on PostgreSQL, SQL Server or SQLite with nothing changed (`DBDATAKIT_TEST_STATE_ENGINE`). A test that opens `NpgsqlConnection`
or `SqlConnection` on its database, or parses its connection string with a provider's builder, runs on one engine only; and a test that
calls `ClearAllPools` evicts every other test's idle connections in a parallel suite, which slows the whole run. The library has what such a
test needs: `Scalar`, `Execute`, `Tables` and `OpenConnection` to look inside, `Login` and `ConnectionWith` for the parts of the connection,
`CreateLogin` for a second login, and `Dispose`, which clears the pool of that database alone.

This reads every tracked C# test source (a `.cs` file in a folder named `tests` or ending `.Tests`) that uses the library
(`TestStateDatabase`, `TestStateDatabases` or `TestFolderStates`), outside the library's own tests, and counts its lines that name a server
provider's connection, builder or data source (`NpgsqlConnection`, `SqlConnection`, `NpgsqlConnectionStringBuilder`,
`SqlConnectionStringBuilder`, `NpgsqlDataSource`) or call `ClearAllPools` on one. SQLite's types are not counted: a test about the SQLite
file of a service (a lock it holds, a file it deletes) is about that engine on purpose.

A file that also reaches a database that is not a state database (a source or a target of a replication, made by its own helper) may name a
provider for that one: such files are in `scripts/test_state_access_baseline.txt`, one `path: count` per line with a comment saying why, and
a file may hold up to that many. The baseline only shrinks: a file with more fails the check and lists each line, and a file with fewer fails
it too, so the line is lowered or deleted in the commit that removes them.

Design: Shared/src/DbDataKit.Testing.State/README.md#what-a-test-does-not-do
Run from anywhere: python3 -I scripts/check_test_state_access.py [root]
"""
import os
import re
import sys

sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))
from check_env_names import tracked_files  # noqa: E402

BASELINE = "scripts/test_state_access_baseline.txt"
LIBRARY_TESTS = "Shared/tests/DbDataKit.Testing.State.Tests/"
USES_LIBRARY = re.compile(r"\b(?:TestStateDatabases?|TestFolderStates)\b")
PROVIDER = re.compile(r"\b(?:(?:Npgsql|Sql)Connection(?:StringBuilder)?|NpgsqlDataSource(?:Builder)?)\b|\bClearAllPools\s*\(")
SQLITE_ONLY = re.compile(r"\bSqlite\w*\.ClearAllPools\s*\(")
COMMENT = re.compile(r"^\s*(?://|\*|/\*)")
USING_DIRECTIVE = re.compile(r"^\s*(?:global\s+)?using\s+(?:static\s+)?[\w.]+(?:\s*=\s*[\w.]+)?\s*;\s*$")


def is_test_source(path):
    if not path.endswith(".cs") or path.startswith(LIBRARY_TESTS):
        return False
    parts = path.split("/")[:-1]
    if any(p in ("bin", "obj") for p in parts):
        return False
    return any(p == "tests" or p.endswith(".Tests") for p in parts)


def provider_lines(text):
    """[(line number, line)] of the lines that name a server provider's types or clear every pool, in a file that uses the library."""
    if not USES_LIBRARY.search(text):
        return []
    found = []
    for i, line in enumerate(text.splitlines()):
        if COMMENT.match(line) or USING_DIRECTIVE.match(line):
            continue
        rest = SQLITE_ONLY.sub("", line)
        if PROVIDER.search(rest):
            found.append((i + 1, line.strip()))
    return found


def load_baseline(root):
    baseline = {}
    path = os.path.join(root, *BASELINE.split("/"))
    if not os.path.exists(path):
        return baseline
    with open(path, encoding="utf-8") as f:
        for line in f:
            line = line.strip()
            if not line or line.startswith("#"):
                continue
            name, _, count = line.rpartition(":")
            baseline[name.strip()] = int(count)
    return baseline


def check(root, files=None):
    """Returns (problems, tolerated): problems fail the check; tolerated is what the baseline still allows."""
    baseline = load_baseline(root)
    found = {}
    for path in sorted(files if files is not None else tracked_files(root)):
        if not is_test_source(path):
            continue
        try:
            with open(os.path.join(root, *path.split("/")), encoding="utf-8", errors="replace") as f:
                lines = provider_lines(f.read())
        except OSError:
            continue
        if lines:
            found[path] = lines
    problems, tolerated = [], []
    for path, lines in found.items():
        allowed = baseline.get(path, 0)
        if len(lines) > allowed:
            problems.append(f"{path}: {len(lines)} line(s) reach a test database through a provider's types or clear every pool, the baseline allows "
                            f"{allowed}. Use the test state library (Scalar, Execute, OpenConnection, Login, ConnectionWith, CreateLogin; "
                            "Shared/src/DbDataKit.Testing.State/README.md):")
            problems.extend(f"    {path}:{n}: {line[:160]}" for n, line in lines)
        elif len(lines) < allowed:
            problems.append(f"{path}: {len(lines)} such line(s) left, the baseline says {allowed}; lower it in {BASELINE}")
        else:
            tolerated.append(f"{path}: {len(lines)} (baseline)")
    for path in sorted(set(baseline) - set(found)):
        problems.append(f"{path}: no such line left, the baseline says {baseline[path]}; delete its line in {BASELINE}")
    return problems, tolerated


def main(argv):
    root = os.path.abspath(argv[1]) if len(argv) > 1 else os.path.abspath(os.path.join(os.path.dirname(__file__), ".."))
    problems, tolerated = check(root)
    for p in problems:
        print(p)
    if problems:
        print(f"{len(problems)} problem(s)")
        return 1
    print(f"check_test_state_access: no test reaches a state database through a provider's types outside the baseline ({len(tolerated)} file(s) in it).")
    return 0


if __name__ == "__main__":
    sys.exit(main(sys.argv))
