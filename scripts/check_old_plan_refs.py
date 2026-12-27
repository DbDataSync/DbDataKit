#!/usr/bin/env python3
"""No new reference to the deleted plans or their row ids.

The open work is in planning/ (`<SLUG>-<n>`, `<SLUG>-P<n>`); the numbered plans that came before it are deleted, and a reference to one of them
(`plan 33`, `(plan 28c E17)`, `22a QG11`, `SC23`) tells a reader nothing they can open. This check reads every tracked text file in scope and
finds these kinds of reference:

  * a plan by number: `plan 33`, `Plan 28c`, `plans 13a`, with the row that follows it when there is one (`plan 13a, L06`, `plan 27a, decision
    SD13`). Only the numbers the deleted plans had count (00 to 36 and their lettered parts such as 13c, 22a, 28c), so `plan 2` or
    `Plan 2026-10-12-...` (a Build plan id) is not one;
  * a plan number and a row without the word plan: `28c E17`, `33 SC23`, and with a comma between them when the number is lettered
    (`22a, QG11`; `32, X64` is an enum, not a reference);
  * a row id alone whose letters only the deleted plans used: `SC23`, `GP16`, `DBR17`, `QE5`, `ED12` (the list is `ROW_PREFIXES`; a row id of one
    letter, such as `E17` or `D8`, counts only after a plan number, since `E1`, `C3` or `D8` alone is too often something else);
  * a link to a file of the old plans folder: `docs/plans/33-fewer-services.md`. The folder named as a whole (`the folder docs/plans`, where git
    keeps the old plans) is not a reference to a plan; `check_plans.py` refuses `docs/plans/` in markdown files;
  * a phase of the old Sync plans, the numbered steps its comments used to cite:
      - by the word: `phase 109h`, `phase-90 cache`, `pre-phase-168V`. In `DbDataBuild/docs/`, `phases <n>` names the phases of Build's own
        implementation plan and is not counted;
      - the word and its number split over two lines of a comment (`phase` at the end of one line, `124` at the start of the next, after
        `//`, `///`, `#`, `*`, `--` or `<!--`), and the same for `plan`;
      - a bare id, a number of two or three digits and one capital letter (`168V`, `187J`, `185J/186J`), leaving out the letters C# puts after
        a number (`42L`, `100M`, `7D`, `1F`, `3U`);
      - a bare id of the 109 to 199 range and one small letter (`109h`, `109h/109i`), leaving out the letters of time units and number
        suffixes (`100m`, `30s`, `100d`, `128u`), with `109d` named on its own because its letter is one of them;
      - `pre-175M`: the state before a phase.

A planning id of today never matches: a row id preceded by `-` is not counted, so `CODECLEANUP-6` and `CODECLEANUP-P4` pass.

Out of scope, for good:

  * `planning/`: the open work; `check_plans.py` keeps it consistent;
  * the history files: the release notes (`docs/releases.md`, `docs/release-notes-pending.md`, `docs/release-notes/`), `docs/ci-lessons.md`
    (each entry names the plan of its day and is never rewritten), the research notes under `DbDataBuild/docs/research/`, and the scripts of
    earlier renames with their tests (`scripts/rename_*`);
  * this check, its test and its baseline, and `check_decision_text.py` with its test (they hold the patterns);
  * binary files, and the git history.

The references found when the check was added are in `scripts/old_plan_refs_baseline.txt`, one `path: count` per line. A file may hold up to its
count; a file that is not listed may hold none. The check fails, naming the file and each line with a reference, when a file holds more than its
count (or any, when it is not listed). It warns, and passes, when a file holds fewer than its count or none any more (or is gone): several people
edit these files at once, and a rewritten comment should not fail their build over a baseline line they do not own. The warning says the line can
shrink; `--shrink-baseline` lowers every count to what is left and deletes the lines at zero (it never raises a count or adds a file).

Files come from `repo_files.list_files`; a folder that is not a repository is walked.
Run from anywhere: python3 -I scripts/check_old_plan_refs.py [--shrink-baseline] [root]
"""
import os
import re
import sys

sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))
import repo_files  # noqa: E402

BASELINE = "scripts/old_plan_refs_baseline.txt"

# The ids of the deleted plans (their file names under the old docs/plans/ folder).
PLAN_IDS = (
    "00", "01", "02", "03", "04", "05", "06", "07", "07a", "08", "09", "10", "11", "12", "13", "13a", "13b", "13c", "14", "14a", "15", "16", "17",
    "18", "19", "20", "21", "22", "22a", "23", "23a", "24", "24a", "25", "26", "27", "27a", "28", "28a", "28b", "28c", "29", "29a", "29b", "30",
    "31", "32", "33", "34", "35", "36",
)
# Letters of the row ids of the deleted plans that nothing else in the repository uses before a number (checked against the tree when the check was
# added: `PG14`, a PostgreSQL version, is why `PG` is not here; `CI` is left out for the same kind of reason).
ROW_PREFIXES = (
    "AG", "AP", "AX", "BK", "CH", "CW", "DBR", "EA", "ED", "FQ", "GP", "IS", "IX", "KN", "PB", "QE", "QF", "QG", "QR", "QU", "RC", "SC", "SD",
    "SL", "SW", "TR", "UC", "UE", "UI", "XL",
)

_PLAN = "(?:" + "|".join(sorted(PLAN_IDS, key=len, reverse=True)) + ")"
_LETTERED = "(?:" + "|".join(p for p in PLAN_IDS if p[-1].isalpha()) + ")"
_ROW = r"[A-Z]{1,4}[0-9]{1,3}(?:[a-z][0-9]{0,2})?"  # SC23, R27d, SC23d2
_PREFIX = "(?:" + "|".join(sorted(ROW_PREFIXES, key=len, reverse=True)) + ")"
PATTERN = re.compile(
    rf"\b[Pp]lans? {_PLAN}\b(?:,? (?:decisions? |slices? |rows? )?(?<![\w-]){_ROW}\b)?"
    rf"|(?<![\w.-])(?:{_PLAN}|{_LETTERED},) (?:decisions? |slices? )?{_ROW}\b"
    rf"|(?<![\w./-]){_PREFIX}[0-9]{{1,3}}(?:[a-z][0-9]{{0,2}})?\b"
    rf"|docs/plans/[0-9]"
)

_COMMENT_BREAK = r"[ \t]*\r?\n[ \t]*(?:///?|#|\*|--|<!--)?[ \t]*"
PHASE_PATTERN = re.compile(
    r"\b(?:pre-)?[Pp]hases?[- ][0-9]{1,3}[A-Za-z]?\b"
    r"|(?<![\w./#:+\-'\"])(?:[3-9][0-9]|1[0-9][0-9])[ABCEG-KN-TV-Z](?:/[0-9]{2,3}[A-Z])?(?![\w\"%])"
    r"|(?<![\w./#:+\-'\"])1[0-9][0-9][abceg-knopqrtv-z](?:/1[0-9][0-9][a-z])?(?![\w\"%(])"
    r"|\b109d\b"
    r"|\bpre-[0-9]{2,3}[A-Z]\b"
)
WRAPPED_PATTERN = re.compile(rf"\b(?:[Pp]hases?|[Pp]lans?){_COMMENT_BREAK}[0-9]{{1,3}}[A-Za-z]?\b")
# Where `phases <n>` is not an old Sync phase: Build's docs name the phases of Build's own implementation plan.
PHASES_OWN_PLAN = ("DbDataBuild/docs/",)

# Files out of scope for good: path (relative, '/') -> why.
EXEMPT_FILES = {
    "docs/ci-lessons.md": "each lesson names the plan of its day, and entries are not rewritten",
    "docs/releases.md": "the release history",
    "docs/release-notes-pending.md": "release notes are never cut",
    "scripts/check_old_plan_refs.py": "this script holds the patterns",
    "scripts/tests/test_check_old_plan_refs.py": "the test of this script",
    "scripts/check_decision_text.py": "it refuses a decision id of the deleted plans (`13c D19`) and names one as an example",
    "scripts/tests/test_check_decision_text.py": "the test of check_decision_text.py",
    BASELINE: "the baseline names the files, not references",
}
EXEMPT_PREFIXES = (
    "planning/",  # the open work, kept consistent by check_plans.py
    "docs/release-notes/",  # the release notes of each release
    "DbDataBuild/docs/research/",  # research notes, history of what was tried
    "scripts/rename_",  # the scripts of earlier renames
    "scripts/tests/test_rename_",
    "licenses/",  # third-party licence texts, kept byte for byte as their authors wrote them ('the RC4, RSA, ...' in libgit2's)
)


def in_scope(rel):
    return rel not in EXEMPT_FILES and not rel.startswith(EXEMPT_PREFIXES)


def tracked_files(root):
    """The repository's files (relative, '/'), as `repo_files.list_files` lists them."""
    return repo_files.list_files(root)


# Every reference holds one of these; the full pattern runs only on the lines that do, which keeps the check at about a second.
CANDIDATE = re.compile(r"[A-Z][0-9]|lans? [0-9]|docs/plans/")
PHASE_CANDIDATE = re.compile(r"hase|[0-9][A-Za-z]|pre-|lans?[ \t]*\r?\n")


def _by_line(text, candidate, find):
    """{line number: [matched text, ...]} for the lines holding `candidate`, with `find(line)` run on each."""
    out = {}
    last_start, number = 0, 1
    seen = set()
    for m in candidate.finditer(text):
        start = text.rfind("\n", 0, m.start()) + 1
        if start in seen:
            continue
        seen.add(start)
        number += text.count("\n", last_start, start)
        last_start = start
        end = text.find("\n", start)
        found = find(text[start:] if end < 0 else text[start:end])
        if found:
            out[number] = found
    return out


def _phase_refs(rel, line):
    found = PHASE_PATTERN.findall(line)
    if rel.startswith(PHASES_OWN_PLAN):
        found = [f for f in found if not f.lower().startswith("phases ")]
    return found


def references(text, rel=""):
    """[(line number, [matched text, ...])] for each line of `text` with a reference; a reference split over two lines counts on its first."""
    lines = _by_line(text, CANDIDATE, PATTERN.findall)
    for number, found in _by_line(text, PHASE_CANDIDATE, lambda line: _phase_refs(rel, line)).items():
        lines.setdefault(number, []).extend(found)
    for m in WRAPPED_PATTERN.finditer(text):
        first = text.count("\n", 0, m.start()) + 1
        lines.setdefault(first, []).append(" ".join(m.group(0).split()))
        # The number on the second line may be a bare id as well (`phase` / `195S`): one reference, counted once, on its first line.
        number = re.search(r"[0-9]{1,3}[A-Za-z]?$", m.group(0)).group(0)
        second = lines.get(first + 1, [])
        for i, found in enumerate(second):
            if found.split("/")[0] == number:
                del second[i]
                break
        if first + 1 in lines and not second:
            del lines[first + 1]
    return sorted(lines.items())


def hits(root):
    """{path: [(line number, [matched text, ...])]} for every tracked text file in scope."""
    found = {}
    for rel in tracked_files(root):
        if not in_scope(rel):
            continue
        try:
            with open(os.path.join(root, rel), "rb") as f:
                data = f.read()
        except OSError:
            continue  # listed by git but gone from the worktree (deleted, not yet committed): nothing to read
        if b"\0" in data:
            continue
        lines = references(data.decode("utf-8", "replace"), rel)
        if lines:
            found[rel] = lines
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


def count_of(lines):
    return sum(len(found) for _, found in lines)


def check(root):
    """Returns (problems, warnings): problems fail the check; warnings name baseline lines that can shrink."""
    baseline = load_baseline(root)
    found = hits(root)
    problems, warnings = [], []
    for rel, lines in sorted(found.items()):
        allowed = baseline.get(rel, 0)
        count = count_of(lines)
        if count > allowed:
            why = "not in the baseline" if allowed == 0 else f"{count} references, the baseline allows {allowed}"
            for number, matched in lines:
                problems.append(f"{rel}:{number}: names a deleted plan or its row ({', '.join(matched)}); {why}")
        elif count < allowed:
            warnings.append(f"{rel}: {count} references left, the baseline says {allowed}; the line in {BASELINE} can shrink")
    for rel in sorted(set(baseline) - set(found)):
        warnings.append(f"{rel}: no reference left (or not tracked), the baseline says {baseline[rel]}; delete the line in {BASELINE}")
    return problems, warnings


def shrink_baseline(root):
    """Lowers each count of the baseline to what is left and deletes the lines at zero; never raises a count or adds a file. Returns the lines changed."""
    path = os.path.join(root, BASELINE)
    if not os.path.exists(path):
        return 0
    found = hits(root)
    out, changed = [], 0
    with open(path, encoding="utf-8") as f:
        for line in f:
            text = line.strip()
            if not text or text.startswith("#"):
                out.append(line)
                continue
            name, _, count = text.rpartition(":")
            allowed = int(count)
            left = min(allowed, count_of(found.get(name.strip(), [])))
            if left != allowed:
                changed += 1
            if left:
                out.append(f"{name.strip()}: {left}\n")
    with open(path, "w", encoding="utf-8", newline="\n") as f:
        f.writelines(out)
    return changed


def main(argv):
    args = argv[1:]
    shrink = "--shrink-baseline" in args
    args = [a for a in args if a != "--shrink-baseline"]
    root = os.path.abspath(args[0]) if args else os.path.abspath(os.path.join(os.path.dirname(__file__), ".."))
    if shrink:
        print(f"{shrink_baseline(root)} line(s) of {BASELINE} lowered or deleted")
    try:
        problems, warnings = check(root)
    except ValueError as error:
        print(error)
        return 1
    for w in warnings:
        print(f"warning: {w}")
    for p in problems:
        print(p)
    if problems:
        print(f"{len(problems)} line(s) name a deleted plan or its row: say what the code does, or point at the doc that describes it "
              "(`Design: docs/<path>.md#<anchor>`), never at a plan")
        return 1
    baseline = load_baseline(root)
    print(f"no new reference to a deleted plan ({sum(baseline.values())} references in {len(baseline)} files left in the baseline)")
    return 0


if __name__ == "__main__":
    sys.exit(main(sys.argv))
