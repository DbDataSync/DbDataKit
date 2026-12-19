#!/usr/bin/env python3
"""Every state table holds what a state database may hold, never configuration (docs/configuration.md, "What a state database keeps").

A setting a person chooses is configuration and is kept in the console's configuration repository. scripts/state_tables.txt lists every table a
state module creates (a `CREATE TABLE {table:<name>}` in a .cs file under the products' and the shared libraries' sources, not later dropped by a
`DROP TABLE {table:<name>}` in the same file) with what it holds. This check fails when:

  - a module creates a table the list does not name (add its line, saying what it holds);
  - the list names a table no module creates any more (remove its line);
  - a line's kind is not one of KINDS;
  - a table is listed as `configuration` and is not one of KNOWN_CONFIGURATION, which only shrinks: move the setting into the configuration
    repository instead.

Run from anywhere: python3 -I scripts/check_state_tables.py [root]
"""
import os
import re
import sys

KINDS = {"derived", "environment", "ephemeral", "secret", "content", "history", "people", "configuration"}

# the tables that still hold settings a person chooses; a table leaves this list when its settings move into the configuration repository
KNOWN_CONFIGURATION = {
    ("DbDataKit/src/DbDataKit.Server/SetupItems.cs", "item"),
    ("Shared/src/DbDataKit.State/Runner/RunnerModule.cs", "instance_label"),
    ("Shared/src/DbDataKit.State/Delivery/DeliveryModule.cs", "alert_rule"),
    ("Shared/src/DbDataKit.State/Agents/AgentsModule.cs", "evaluation_minimum"),
}

LIST = os.path.join("scripts", "state_tables.txt")
SKIP_DIRS = {"bin", "obj", "node_modules", ".git", ".claude", "tests", "testenv"}
CREATE = re.compile(r"CREATE TABLE \{table:(\w+)\}")
DROP = re.compile(r"DROP TABLE \{table:(\w+)\}")


def created_tables(root):
    """(file relative to root with forward slashes, table) for every table a source file creates and does not drop."""
    found = set()
    for base, dirs, files in os.walk(root):
        dirs[:] = sorted(d for d in dirs if d not in SKIP_DIRS)
        for name in files:
            if not name.endswith(".cs"):
                continue
            path = os.path.join(base, name)
            with open(path, encoding="utf-8", errors="replace") as f:
                text = f.read()
            if "{table:" not in text:
                continue
            rel = os.path.relpath(path, root).replace(os.sep, "/")
            dropped = set(DROP.findall(text))
            for table in CREATE.findall(text):
                if table not in dropped:
                    found.add((rel, table))
    return found


def listed_tables(root):
    """(file, table) -> (kind, line number), and the problems of lines that do not read."""
    listed, problems = {}, []
    path = os.path.join(root, LIST)
    if not os.path.exists(path):
        return listed, [f"{LIST} is missing: it lists every state table with what it holds."]
    with open(path, encoding="utf-8") as f:
        for number, line in enumerate(f, 1):
            if not line.strip() or line.lstrip().startswith("#"):
                continue
            parts = line.split(None, 3)
            if len(parts) < 4:
                problems.append(f"{LIST}:{number}: a line is `<source file> <table> <kind> <what it holds>`.")
                continue
            source, table, kind = parts[0], parts[1], parts[2]
            if kind not in KINDS:
                problems.append(f"{LIST}:{number}: '{kind}' is not a kind; use one of {', '.join(sorted(KINDS))}.")
            if (source, table) in listed:
                problems.append(f"{LIST}:{number}: {source} {table} is listed twice.")
            listed[(source, table)] = (kind, number)
    return listed, problems


def check(root):
    created = created_tables(root)
    listed, problems = listed_tables(root)
    for source, table in sorted(created - set(listed)):
        problems.append(f"{source} creates the state table '{table}', which {LIST} does not list: add `{source} {table} <kind> <what it holds>`.")
    for (source, table), (_, number) in sorted(listed.items()):
        if (source, table) not in created:
            problems.append(f"{LIST}:{number}: {source} does not create the table '{table}' any more: remove the line.")
    for (source, table), (kind, number) in sorted(listed.items()):
        if kind == "configuration" and (source, table) not in KNOWN_CONFIGURATION:
            problems.append(f"{LIST}:{number}: the table '{table}' of {source} holds configuration, a setting a person chooses. A state database does not "
                            "keep configuration: keep the setting in the console's configuration repository and let the server read its copy.")
    return problems


def main(argv):
    root = argv[1] if len(argv) > 1 else os.path.dirname(os.path.dirname(os.path.abspath(__file__)))
    problems = check(root)
    for p in problems:
        print(p)
    if problems:
        print(f"check_state_tables: {len(problems)} problem(s).")
        return 1
    print(f"check_state_tables: {len(created_tables(root))} state tables, none of them configuration beyond the {len(KNOWN_CONFIGURATION)} known ones.")
    return 0


if __name__ == "__main__":
    sys.exit(main(sys.argv))
