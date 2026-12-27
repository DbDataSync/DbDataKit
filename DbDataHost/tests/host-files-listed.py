"""Names each path in the host's folder that the list of docs/backup-and-recovery.md, "Every file and folder and its backup", does not have.

The host image's check runs it as root, from the root of the repository, after the host has run its services and the signer:

    python3 -I DbDataHost/tests/host-files-listed.py /etc/dbdatakit

The list itself is RecoveryFiles in Shared/src/DbDataKit.Recovery, which a test holds equal to the doc's table; this reads the table because the
host image's job has no .NET. A path is matched as RecoveryFiles.Matches does: the same names, `*` standing for any part of one name, a folder
(ending in `/`) covering what is in it, a file never matching a folder. Both read the cases of Shared/tests/DbDataKit.Recovery.Tests/matching-cases.json
in their tests, so the two copies of the rule stay the same. A folder in the host's folder named for a service or the signer is that owner's data folder.
Design: docs/backup-and-recovery.md#every-file-and-folder-and-its-backup
"""

import os
import re
import sys

DOC = os.path.join("docs", "backup-and-recovery.md")
HEADING = "## Every file and folder and its backup"


def entries():
    with open(DOC, encoding="utf-8") as f:
        lines = f.read().splitlines()
    start = lines.index(HEADING)
    found = []
    for line in lines[start + 1:]:
        if line.startswith("## "):
            break
        if not line.startswith("| ") or line.startswith("| Who ") or line.startswith("| ---"):
            continue
        cells = [c.strip() for c in line.strip("|").split(" | ")]
        owner, place, path = cells[0], cells[1], cells[2]
        found.append((owner, place, "" if path == "(all of it)" else path.strip("`")))
    if not found:
        sys.exit(f"{DOC} has no rows under '{HEADING}'")
    return found


def name(pattern):
    return re.compile("^" + ".*".join(re.escape(p) for p in pattern.split("*")) + "$")


def matches(pattern, path):
    if pattern == "":
        return True
    folder = pattern.endswith("/")
    wanted = pattern.rstrip("/").split("/")
    given = path.rstrip("/").split("/")
    if len(given) < len(wanted) or (len(given) > len(wanted) and not folder):
        return False
    if len(given) == len(wanted) and not folder and path.endswith("/"):
        return False
    return all(name(w).match(g) for w, g in zip(wanted, given))


def within(pattern, folder):
    names = folder.rstrip("/").split("/")
    parts = pattern.split("/")
    return len(parts) > len(names) and all(name(p).match(n) for p, n in zip(parts, names))


def unlisted(listed, owner, place, root, relative=""):
    mine = [p for o, pl, p in listed if o == owner and pl == place]
    found = []
    for entry in sorted(os.listdir(os.path.join(root, relative))):
        full = os.path.join(root, relative, entry)
        is_folder = os.path.isdir(full) and not os.path.islink(full)
        path = (relative + "/" + entry if relative else entry) + ("/" if is_folder else "")
        if owner == "host" and not relative and is_folder and any(o == entry and pl == "data folder" for o, pl, _ in listed):
            found += [entry + "/" + inner for inner in unlisted(listed, entry, "data folder", full)]
            continue
        if any(matches(p, path) for p in mine):
            continue
        if is_folder and any(p.startswith(path) or within(p, path) for p in mine):
            found += unlisted(listed, owner, place, root, path.rstrip("/"))
        else:
            found.append(path)
    return found


def main():
    if len(sys.argv) != 2:
        sys.exit("usage: host-files-listed.py <the host's folder>")
    missing = unlisted(entries(), "host", "host folder", sys.argv[1])
    if missing:
        print(f"{len(missing)} path(s) in {sys.argv[1]} are not in the list of {DOC} (add each to RecoveryFiles with its backup kind):")
        for path in missing:
            print("  " + path)
        return 1
    print(f"every path in {sys.argv[1]} is in the list of {DOC}")
    return 0


if __name__ == "__main__":
    sys.exit(main())
