#!/usr/bin/env python3
"""The freeze rule of formats (plan 24a UC02, "The freeze rule of formats"). docs/formats.json lists each definition and file format
(id, current and previous version, open or frozen). Checks:

  version   the version number the code declares for a format (`version_source`: a file and a regular expression whose group 1 is the
            number) equals `current` in docs/formats.json. A number bumped in the code without an entry in the file fails, and so does an
            entry the code does not say yet.
  frozen    every file of a frozen format (`files`: the schema or definition text, path -> sha256) still has the recorded hash. A frozen
            format is never edited: the change is the next number, with a new entry (current + 1, previous = the old current) and a new
            hash. Line endings do not count (CRLF is read as LF), so Windows and Linux agree.
  entry     each entry is well formed: a unique id, `current` and `previous` whole numbers with previous <= current, a status of `open` or
            `frozen`, a version source that matches, files that exist, and a hash on every file of a frozen format.

  rules     a format not listed in scripts/format_rules_baseline.txt keeps the rules for a new file format (docs/formats.md#rules-for-a-new-file-format).
            Its entry names an `example` file, whose first key is `schema: name/N` with N the current version, whose keys are snake_case
            and whose mappings hold no key twice. `name_keys` lists the dotted paths of the sections whose keys are names the author
            chooses (`*` stands for any one name; list entries add nothing to a path); those keys are not held to snake_case. A format
            that is no document, such as a wire protocol, says why in `no_example` instead. The baseline lists the formats that existed
            before the rules, each with how it differs; they do not fail, and the run prints those that differ.

An open format records no hashes (`sha256` is null): it may still be edited. To freeze one, set its status to frozen and write the hashes
printed by `python3 -I scripts/check_formats.py --hash <file>`.

  --release        a stable release ships only frozen formats: lists each format that is still open and fails when there is one. The release
                   guard (.github/actions/release-guard) runs it before a stable release, which stops naming each open format.
  --release --warn the same list as a warning, and success: a beta, a snapshot and a dry run go on with open formats.
                   Under GitHub Actions each open format is also an annotation (::error:: or ::warning::) and the list goes into the step's
                   summary ($GITHUB_STEP_SUMMARY). Design: docs/releases.md#cutting-a-release

Run from anywhere: python3 -I scripts/check_formats.py [--hash <file> | --release [--warn]] [root]
"""
import hashlib
import json
import os
import re
import sys

sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))
import format_rules  # noqa: E402

REGISTRY = "docs/formats.json"
STATUSES = ("open", "frozen")


def read_bytes(path):
    with open(path, "rb") as f:
        return f.read()


def file_hash(path):
    """sha256 of the file with CRLF read as LF."""
    return hashlib.sha256(read_bytes(path).replace(b"\r\n", b"\n")).hexdigest()


def load(root):
    """Returns (entries, problems): the registry's list of formats, or the problem that stops it being read."""
    path = os.path.join(root, *REGISTRY.split("/"))
    if not os.path.exists(path):
        return None, [f"{REGISTRY}: the format registry is missing"]
    try:
        with open(path, encoding="utf-8") as f:
            registry = json.load(f)
    except ValueError as e:
        return None, [f"{REGISTRY}: not valid JSON: {e}"]
    entries = registry.get("formats") if isinstance(registry, dict) else None
    if not isinstance(entries, list) or not entries:
        return None, [f"{REGISTRY}: `formats` must be a list with at least one format"]
    return entries, []


def open_formats(root):
    """Returns (open, problems): each format that is not frozen as (id, title), or the problem that stops the registry being read."""
    entries, problems = load(root)
    if problems:
        return [], problems
    found = []
    for entry in entries:
        if isinstance(entry, dict) and entry.get("status") != "frozen":
            name = entry.get("id") if isinstance(entry.get("id"), str) else "?"
            title = entry.get("title") if isinstance(entry.get("title"), str) else ""
            found.append((name, title))
    return found, []


def check(root):
    """Returns the list of problems."""
    entries, problems = load(root)
    if problems:
        return problems

    seen = set()
    for index, entry in enumerate(entries):
        name = entry.get("id") if isinstance(entry, dict) else None
        where = f"{REGISTRY}: format '{name}'" if isinstance(name, str) and name else f"{REGISTRY}: formats[{index}]"
        if not isinstance(entry, dict) or not isinstance(name, str) or not name:
            problems.append(f"{where}: an entry is an object with an `id`")
            continue
        if name in seen:
            problems.append(f"{where}: listed twice")
        seen.add(name)

        current, previous, status = entry.get("current"), entry.get("previous"), entry.get("status")
        numbers_ok = all(isinstance(n, int) and not isinstance(n, bool) and n >= 1 for n in (current, previous))
        if not numbers_ok:
            problems.append(f"{where}: `current` and `previous` are whole numbers from 1")
        elif previous > current:
            problems.append(f"{where}: `previous` ({previous}) is above `current` ({current})")
        if status not in STATUSES:
            problems.append(f"{where}: `status` is `open` or `frozen`, not {status!r}")

        source = entry.get("version_source")
        if not isinstance(source, dict) or not isinstance(source.get("file"), str) or not isinstance(source.get("pattern"), str):
            problems.append(f"{where}: `version_source` names a `file` and a `pattern` (group 1 is the number)")
        else:
            problems.extend(check_version(root, where, source, current if numbers_ok else None))

        files = entry.get("files")
        if not isinstance(files, list) or not files:
            problems.append(f"{where}: `files` lists the schema or definition files of the format")
            continue
        for item in files:
            if not isinstance(item, dict) or not isinstance(item.get("path"), str):
                problems.append(f"{where}: each of `files` has a `path`")
                continue
            problems.extend(check_file(root, where, item, status))
    problems.extend(format_rules.check(root, entries, REGISTRY))
    return problems


def check_version(root, where, source, current):
    file = os.path.join(root, *source["file"].split("/"))
    if not os.path.exists(file):
        return [f"{where}: its version source {source['file']} does not exist"]
    try:
        found = re.findall(source["pattern"], read_bytes(file).decode("utf-8"))
    except re.error as e:
        return [f"{where}: its version pattern is not a regular expression: {e}"]
    if len(found) != 1:
        return [f"{where}: the pattern {source['pattern']!r} matches {len(found)} times in {source['file']}; it must match once"]
    number = found[0] if isinstance(found[0], str) else found[0][0]
    if current is not None and number != str(current):
        return [f"{where}: {source['file']} declares version {number} but {REGISTRY} says current {current}: "
                f"a bumped format needs its entry (current {number}, previous {current}, the new hashes) in the same change"]
    return []


def check_file(root, where, item, status):
    rel = item["path"]
    file = os.path.join(root, *rel.split("/"))
    recorded = item.get("sha256")
    if not os.path.exists(file):
        return [f"{where}: {rel} does not exist"]
    if status != "frozen":
        return []
    if not isinstance(recorded, str) or not re.fullmatch(r"[0-9a-f]{64}", recorded):
        return [f"{where}: frozen, so {rel} needs its sha256 (python3 -I scripts/check_formats.py --hash {rel})"]
    actual = file_hash(file)
    if actual != recorded:
        return [f"{where}: frozen, but {rel} changed (sha256 {actual[:12]}..., recorded {recorded[:12]}...): a frozen format is not edited; "
                f"the change is the next number, with a new entry in {REGISTRY}"]
    return []


def release(root, warn, env):
    """The release check: lists each open format; returns 1 when there is one and `warn` is false. `env` is the process environment
    (GITHUB_ACTIONS and GITHUB_STEP_SUMMARY turn on the annotations and the summary)."""
    found, problems = open_formats(root)
    if problems:
        for p in problems:
            print(p)
        return 1
    if not found:
        print("every format of docs/formats.json is frozen")
        return 0
    if warn:
        headline = f"{len(found)} format(s) of {REGISTRY} still open: a stable release would stop here; this release goes on"
    else:
        headline = f"{len(found)} format(s) of {REGISTRY} still open: a stable release ships only frozen formats; freeze each one first"
    lines = [f"{name} ({title})" if title else name for name, title in found]
    print(headline)
    for line in lines:
        print(f"  {line}")
    if env.get("GITHUB_ACTIONS") == "true":
        level = "warning" if warn else "error"
        for line in lines:
            print(f"::{level}::format {line} is open in {REGISTRY}")
    summary = env.get("GITHUB_STEP_SUMMARY")
    if summary:
        with open(summary, "a", encoding="utf-8") as f:
            f.write(f"### {'Warning' if warn else 'Stopped'}: open formats\n\n{headline}.\n\n")
            f.writelines(f"- `{name}`{': ' + title if title else ''}\n" for name, title in found)
            f.write("\n")
    return 0 if warn else 1


def main(argv, env=None):
    env = os.environ if env is None else env
    args = argv[1:]
    if len(args) == 2 and args[0] == "--hash":
        print(file_hash(args[1]))
        return 0
    is_release = "--release" in args
    warn = "--warn" in args
    rest = [a for a in args if a not in ("--release", "--warn")]
    if (warn and not is_release) or len(rest) > 1 or any(a.startswith("--") for a in rest):
        print("usage: check_formats.py [--hash <file> | --release [--warn]] [root]")
        return 2
    root = os.path.abspath(rest[0]) if rest else os.path.abspath(os.path.join(os.path.dirname(__file__), ".."))
    if is_release:
        return release(root, warn, env)
    problems = check(root)
    for p in problems:
        print(p)
    for name, difference in format_rules.differing(root):
        print(f"predates the rules for a new format: {name}: {difference}")
    print(f"{len(problems)} problem(s)" if problems else "the formats agree with docs/formats.json")
    return 1 if problems else 0


if __name__ == "__main__":
    sys.exit(main(sys.argv))
