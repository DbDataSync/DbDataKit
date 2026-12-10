#!/usr/bin/env python3
"""Every service whose command line has the shared `state` verbs must say in its dist.json `notes` how to name its state database, on SQL Server
or PostgreSQL, by naming `<program> state init`; a service never keeps its state in SQLite, so a note that mentions SQLite is wrong. Standard
library only. Exit code 1 when a note is missing or wrong."""
import json
import os
import sys

# product folder -> program name; DbDataStore, DbDataBuild and DbDataSync have no `state` noun since plan 33 SC23 deleted their servers (they are not listed)
PRODUCTS = {"DbDataKit": "dbdatakit-console", "DbDataGateway": "dbdatakit-gateway", "DbDataRunner": "dbdatakit-runner", "DbDataWorkspace": "dbdatakit-workspace"}


def problems(root):
    found = []
    for folder, program in PRODUCTS.items():
        path = os.path.join(root, folder, "dist.json")
        try:
            with open(path, encoding="utf-8") as f:
                notes = json.load(f).get("notes", "")
        except (OSError, ValueError) as ex:
            found.append(f"{folder}/dist.json cannot be read: {ex}")
            continue
        if f"{program} state init" not in notes:
            found.append(f"{folder}/dist.json: `notes` must name `{program} state init` (how to name the state database on SQL Server or PostgreSQL)")
        if "sqlite" in notes.lower():
            found.append(f"{folder}/dist.json: `notes` mentions SQLite, and a service's state is on SQL Server or PostgreSQL: say how to name that database instead")
    return found


def main(root):
    found = problems(root)
    for line in found:
        print(line)
    if not found:
        print("every service with the state verbs names `state init` in its dist.json notes, and none mentions SQLite")
    return 1 if found else 0


if __name__ == "__main__":
    sys.exit(main(os.path.dirname(os.path.dirname(os.path.abspath(__file__)))))
