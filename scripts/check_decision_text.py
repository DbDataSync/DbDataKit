#!/usr/bin/env python3
"""Docs and code say how the product works, never who decided it or when.

A decision the owner made is written into the doc that describes that part of the product, as how it works; the record of who decided what is in
planning/ and in commit messages (the `writing` skill, "Never write"; docs/code-comments.md). This check fails, naming the file, the line and the
text, on these patterns:

  * in the docs (every text file under `docs/`):
      - a decision table: a Markdown table whose header row has a cell `Decision`, `Decisions` or `Decided` (any case, bold or not);
      - `Decided (owner`;
      - `(owner, <date>)`, the date written YYYY-MM-DD, with or without the comma: `(owner, 2026-11-16)`, `(owner 2026-11-15)`;
      - `Default taken`;
  * in the code (every file outside `docs/` that is not Markdown: source, tests, scripts, schemas, workflows): the same three phrases, and a
    decision id of the deleted plans' tables, `13c D<n>` or `decision D<n>` (`13c D19`, `decision D8`). A comment that needs the design points at
    the doc that has it: `Design: docs/<path>.md#<anchor>`.

Left out:

  * `planning/`: the subjects, proposals and the owner's answers are where decisions are recorded;
  * the history under `docs/`, whose entries are added and never rewritten: the release notes (`docs/releases.md`,
    `docs/release-notes-pending.md`, `docs/release-notes/`), `docs/ci-lessons.md`, `docs/ci-flakes.md` and `docs/ci-failures.md`;
  * `docs/formats.json`: a shared file changed only by added entries, whose notes keep the owner's words with their dates (a format's note says
    "open again (owner, 2026-12-22)");
  * Markdown outside `docs/` (the READMEs, DESIGN files, agent and skill instructions): the `writing` skill covers them, and the root `CLAUDE.md`,
    which only the owner changes, uses `(owner, <date>)`;
  * this check and its test, and `check_old_plan_refs.py` with its test: they hold the patterns as text;
  * files that are not UTF-8 text.

Files come from `repo_files.list_files`; a folder that is not a repository is walked.
Run from anywhere: python3 -I scripts/check_decision_text.py [root]
"""
import os
import re
import sys

sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))
import repo_files  # noqa: E402

DOCS = "docs/"
# Under docs/: history that is added to and never rewritten, and the shared list of formats.
DOC_HISTORY = ("docs/releases.md", "docs/release-notes-pending.md", "docs/release-notes/", "docs/ci-lessons.md", "docs/ci-flakes.md",
               "docs/ci-failures.md", "docs/formats.json")
OUT_OF_SCOPE = ("planning/",)
# The checks whose text and tests hold these patterns.
PATTERN_HOLDERS = frozenset({
    "scripts/check_decision_text.py", "scripts/tests/test_check_decision_text.py",
    "scripts/check_old_plan_refs.py", "scripts/tests/test_check_old_plan_refs.py",
})

PHRASES = re.compile(r"Decided \(owner|\(owner,? \d{4}-\d{2}-\d{2}\)|Default taken")
DECISION_IDS = re.compile(r"(?<![\w.-])13c D\d+\b|\b[Dd]ecision D\d+\b")
_TABLE_ROW = re.compile(r"^\s*\|.*\|\s*$")
_SEPARATOR = re.compile(r"^\s*\|(?:\s*:?-{3,}:?\s*\|)+\s*$")
_DECISION_HEADER = frozenset({"decision", "decisions", "decided"})


def is_decision_header(line, following):
    """True when `line` is the header row of a Markdown table (the row under it is the separator) and one of its cells says decision."""
    if not _TABLE_ROW.match(line) or not _SEPARATOR.match(following):
        return False
    cells = [cell.strip().strip("*_").strip().lower() for cell in line.strip().strip("|").split("|")]
    return any(cell in _DECISION_HEADER for cell in cells)


def check_text(path, text):
    """The problems of one file: `path` is relative with '/' separators."""
    problems = []
    in_docs = path.startswith(DOCS)
    lines = text.splitlines()
    for index, line in enumerate(lines):
        number = index + 1
        for match in PHRASES.finditer(line):
            problems.append(f"{path}:{number}: \"{match.group(0)}\" records a decision; write how the product works, and keep who decided it and when "
                            "in planning/ or the commit message")
        if in_docs:
            if index + 1 < len(lines) and is_decision_header(line, lines[index + 1]):
                problems.append(f"{path}:{number}: a decision table; describe what the product does in each row, under a heading that says what the "
                                "rows are")
        else:
            for match in DECISION_IDS.finditer(line):
                problems.append(f"{path}:{number}: \"{match.group(0)}\" cites a decision of the deleted plans; say the reason in the comment, or point "
                                "at the doc that has the design (Design: docs/<path>.md#<anchor>)")
    return problems


def in_scope(path):
    if path in PATTERN_HOLDERS or path.startswith(OUT_OF_SCOPE):
        return False
    if path.startswith(DOCS):
        return not path.startswith(DOC_HISTORY)
    return not path.endswith(".md")


def check(root):
    problems = []
    for path in repo_files.list_files(root):
        if not in_scope(path):
            continue
        try:
            with open(os.path.join(root, *path.split("/")), encoding="utf-8-sig") as f:
                text = f.read()
        except (OSError, UnicodeDecodeError):
            continue
        problems.extend(check_text(path, text))
    return problems


def main(argv):
    root = os.path.abspath(argv[1]) if len(argv) > 1 else os.path.abspath(os.path.join(os.path.dirname(__file__), ".."))
    problems = check(root)
    for p in problems:
        print(p)
    print(f"{len(problems)} problem(s)" if problems else "no decision recorded in the docs or the code")
    return 1 if problems else 0


if __name__ == "__main__":
    sys.exit(main(sys.argv))
