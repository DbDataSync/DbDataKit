#!/usr/bin/env python3
"""`test` and `main` move only by the promotion run; every workflow that runs for a branch runs for `dev`.

Everything lands on `dev`: pull requests and the sessions' planning commits. The promotion run moves `test` to a commit of `dev` whose CI is green,
runs the full run there, and fast-forwards `main` to it when it passes (CLAUDE.md, "Branches"). So no workflow or script of the repository writes
`test` or `main`, except the promotion run, named in ALLOWED below. This check reads every workflow, action and script and fails, naming the file
and line, on:

  - a `git push` whose destination is `test` or `main` (`git push origin main`, `HEAD:test`, `x:refs/heads/main`, a `default_branch` expression),
    or that pushes every branch (`--all`, `--mirror`), or that names no destination (`git push`, `git push origin`, `HEAD`), since what it writes
    depends on the branch checked out;
  - a Python call that passes "push" and a literal destination `test` or `main` (`git("push", remote, "x:refs/heads/main")`);
  - a GitHub API call that writes the ref `test` or `main` (`git/refs/heads/main` with a method other than GET) or merges into it (`/merges` with
    `base=main`);
  - a step that uses an action made to push commits (ACTIONS_THAT_PUSH);
  - a workflow that runs on pull requests into, or pushes to, a branch other than `dev` (`main`, `test`, or `next`, the old name of `dev`):
    nobody opens a pull request into `test` or `main`, and the promotion run's pushes to them start no workflow, so such a trigger never fires;
  - in the files of ALLOWED, a forced push (`--force`, `-f`, `--force-with-lease`, a `+` refspec): `test` and `main` move by fast-forward only;
  - a `git push` (or a Python call that passes "push") whose destination is the branch `status` in any file but STATUS_WRITER, the status page's
    workflow, which only CI runs; and in STATUS_WRITER, a push whose destination is not `status`, or that is forced: it adds a commit to the page's
    branch and writes nothing else.

It reads literal text: a destination held in a variable (`HEAD:refs/heads/$BRANCH`) is not resolved. Tests and fixtures (any folder `tests`) are not
read: they push to repositories they make themselves.
Run from anywhere: python3 -I scripts/check_branches.py [root]
Design: docs/ci-lessons.md#the-branches-dev-test-and-main
"""
import os
import re
import shlex
import sys

# The branches only the promotion run writes, and the one branch a workflow's pull request and push triggers may name.
PROTECTED = ("main", "test")
DEV = "dev"

# Files allowed to write `test` and `main`, with why. They may push only without forcing.
ALLOWED = {
    ".github/workflows/promotion.yml": "the promotion run: it fast-forwards test to a green commit of dev, and main to a commit of test that "
                                       "passed the full run",
}

# The one file that writes the branch `status` (the status page, docs/ci-lessons.md, "The status page"); it writes no other branch.
STATUS_WRITER = ".github/workflows/status.yml"
STATUS_BRANCH = "status"

# Marketplace actions whose job is to push commits; a workflow pushes with `git push` instead, so this check can read where to.
ACTIONS_THAT_PUSH = ("ad-m/github-push-action", "stefanzweifel/git-auto-commit-action", "EndBug/add-and-commit")

EXTENSIONS = (".yml", ".yaml", ".sh", ".bash", ".ps1", ".psm1", ".py", ".cmd", ".bat")
SKIP_DIRS = {".git", "node_modules", "bin", "obj", "tests", ".native-archives", ".duckdb"}
SELF = "scripts/check_branches.py"

GIT_PUSH = re.compile(r"\bgit\s+(?:(?:-C|-c)\s+\S+\s+)*push\b(.*)")
OPTIONS_WITH_VALUE = {"-o", "--push-option", "--repo", "--receive-pack", "--exec"}
END_OF_COMMAND = re.compile(r"\s(?:;|&&|\|\||\||#|2>|>|\))|[;`]|\)\s*$")
PY_PUSH = re.compile(r"""["']push["']""")
PY_MAIN_DEST = re.compile(r"""["'](?:[^"'\s]*:)?\+?(?:refs/heads/)?(?:main|test)["']""")
API_MAIN_REF = re.compile(r"git/refs/heads/(?:main|test|\$\{\{\s*github\.event\.repository\.default_branch\s*\}\})\b")
API_WRITE = re.compile(r"(?:--method|-X)\s+[\"']?(?:PATCH|POST|PUT|DELETE)\b|-[fF]\s+sha=", re.I)
API_MERGES = re.compile(r"/merges\b.*base=(?:main\b|test\b|\$\{\{\s*github\.event\.repository\.default_branch)")
USES = re.compile(r"^\s*-?\s*uses:\s*['\"]?([^@'\"\s]+)")


def is_main(dest):
    """True when the destination is `test` or `main` (or the default branch, by expression)."""
    dest = dest.lstrip("+")
    return dest in PROTECTED or dest in tuple("refs/heads/" + b for b in PROTECTED) or "default_branch" in dest


def push_problem(rest):
    """What is wrong with the arguments of one `git push`, or None."""
    rest = END_OF_COMMAND.split(" " + rest, maxsplit=1)[0]
    try:
        words = shlex.split(rest, comments=False, posix=True)
    except ValueError:
        words = rest.split()
    positional, skip, tags_only = [], False, False
    for word in words:
        if skip:
            skip = False
            continue
        if word in ("--all", "--mirror"):
            return f"`git push {word}` pushes every branch, test and main among them"
        if word in ("--tags", "--follow-tags"):
            tags_only = True
            continue
        if word in OPTIONS_WITH_VALUE:
            skip = True
            continue
        if word.startswith("-"):
            continue
        positional.append(word)
    refspecs = positional[1:]
    if not refspecs:
        if tags_only:
            return None
        return "`git push` names no destination, so it writes whatever branch is checked out: name it (`<commit>:refs/heads/<branch>`)"
    for spec in refspecs:
        dest = spec.split(":", 1)[1] if ":" in spec else spec
        if is_main(dest):
            name = dest.lstrip("+").replace("refs/heads/", "")
            return f"`git push` writes {name if name in PROTECTED else 'main'} (`{spec}`)"
        if dest.lstrip("+") == "HEAD":
            return f"`git push` to `{spec}` writes whatever branch is checked out: name it (`<commit>:refs/heads/<branch>`)"
    return None


def push_destinations(rest):
    """The destinations (`x` of `src:x`, or the refspec) of one `git push`'s arguments."""
    rest = END_OF_COMMAND.split(" " + rest, maxsplit=1)[0]
    try:
        words = shlex.split(rest, comments=False, posix=True)
    except ValueError:
        words = rest.split()
    positional, skip = [], False
    for word in words:
        if skip:
            skip = False
        elif word in OPTIONS_WITH_VALUE:
            skip = True
        elif not word.startswith("-"):
            positional.append(word)
    return [(spec.split(":", 1)[1] if ":" in spec else spec).lstrip("+") for spec in positional[1:]]


def is_status(dest):
    return dest in (STATUS_BRANCH, "refs/heads/" + STATUS_BRANCH)


PY_STATUS_DEST = re.compile(r"""["'](?:[^"'\s]*:)?\+?(?:refs/heads/)?status["']""")


def status_problems(rel, text):
    """Pushes to the branch `status` outside STATUS_WRITER, and pushes of STATUS_WRITER to anything else or forced."""
    found = []
    for number, line in logical_lines(text):
        if line.strip().startswith("#"):
            continue
        for match in GIT_PUSH.finditer(line):
            dests = push_destinations(match.group(1))
            if rel == STATUS_WRITER:
                others = [d for d in dests if not is_status(d)]
                if others or not dests:
                    found.append((number, f"the status page's workflow pushes only to `refs/heads/{STATUS_BRANCH}`, not to "
                                          f"{', '.join(f'`{d}`' for d in others) or 'no named branch'}"))
                force = force_problem(match.group(1))
                if force:
                    found.append((number, force.replace("the promotion run moves test and main by fast-forward only",
                                                        "the status page adds a commit to its branch, never forced")))
            elif any(is_status(d) for d in dests):
                found.append((number, f"`git push` writes the branch `{STATUS_BRANCH}`, which only the status page's workflow ({STATUS_WRITER}) writes"))
        if rel.endswith(".py") and rel != STATUS_WRITER and PY_PUSH.search(line) and PY_STATUS_DEST.search(line):
            found.append((number, f"a push to the branch `{STATUS_BRANCH}`, which only the status page's workflow ({STATUS_WRITER}) writes"))
    return found


def force_problem(rest):
    """What forces the push in the arguments of one `git push`, or None."""
    rest = END_OF_COMMAND.split(" " + rest, maxsplit=1)[0]
    try:
        words = shlex.split(rest, comments=False, posix=True)
    except ValueError:
        words = rest.split()
    for word in words:
        if word in ("--force", "-f", "--force-if-includes") or word.startswith("--force-with-lease"):
            return f"`git push {word}` forces the push: the promotion run moves test and main by fast-forward only"
        if word.startswith("+") and not word.startswith("++"):
            return f"`git push` with the refspec `{word}` forces the push: the promotion run moves test and main by fast-forward only"
    return None


def forced_pushes(text):
    found = []
    for number, line in logical_lines(text):
        if line.strip().startswith("#"):
            continue
        for match in GIT_PUSH.finditer(line):
            problem = force_problem(match.group(1))
            if problem:
                found.append((number, problem))
    return found


def logical_lines(text):
    """Lines with shell continuations (a trailing backslash or PowerShell backtick) joined; each with the number of its first line."""
    out, buffer, start = [], "", 0
    for number, line in enumerate(text.splitlines(), 1):
        if not buffer:
            start = number
        stripped = line.rstrip()
        if stripped.endswith("\\") or stripped.endswith("`"):
            buffer += stripped[:-1] + " "
            continue
        out.append((start, buffer + line))
        buffer = ""
    if buffer:
        out.append((start, buffer))
    return out


def file_problems(rel, text):
    found = []
    python = rel.endswith(".py")
    for number, line in logical_lines(text):
        code = line.strip()
        if code.startswith("#") and not python:
            continue
        if python and code.startswith("#"):
            continue
        for match in GIT_PUSH.finditer(line):
            problem = push_problem(match.group(1))
            if problem:
                found.append((number, problem))
        if python and PY_PUSH.search(line) and PY_MAIN_DEST.search(line):
            found.append((number, "a push to test or main (a literal destination `test` or `main`)"))
        if python and PY_PUSH.search(line) and re.search(r"""["']--(?:all|mirror)["']""", line):
            found.append((number, "a push of every branch, test and main among them"))
        if API_MAIN_REF.search(line) and API_WRITE.search(line):
            found.append((number, "a GitHub API call that writes the ref test or main"))
        if API_MERGES.search(line):
            found.append((number, "a GitHub API merge into test or main"))
        uses = USES.match(line)
        if uses and uses.group(1).lower() in {a.lower() for a in ACTIONS_THAT_PUSH}:
            found.append((number, f"the action `{uses.group(1)}` pushes commits: push with `git push` naming the branch"))
    return found


def trigger_branches(text, event):
    """The `branches:` of one trigger of a workflow (`on:` at the top level, the event at two spaces) and the number of its line, or (None, 0)
    when the event has none."""
    lines = text.splitlines()
    inside_on, inside_event, branches, listing, at = False, False, None, False, 0
    for number, line in enumerate(lines, 1):
        if re.match(r"^on:\s*$", line):
            inside_on = True
            continue
        if inside_on and re.match(r"^\S", line):
            break
        if not inside_on:
            continue
        head = re.match(r"^  (\w[\w-]*):", line)
        if head:
            inside_event = head.group(1) == event
            listing = False
            continue
        if not inside_event:
            continue
        inline = re.match(r"^    branches:\s*\[(.*)\]\s*$", line)
        if inline:
            branches = [b.strip().strip("'\"") for b in inline.group(1).split(",") if b.strip()]
            listing, at = False, number
            continue
        if re.match(r"^    branches:\s*$", line):
            branches, listing, at = [], True, number
            continue
        item = re.match(r"^      -\s*['\"]?([^'\"#\s]+)", line)
        if listing and item:
            branches.append(item.group(1))
            continue
        if re.match(r"^    \S", line):
            listing = False
    return branches, at


def workflow_problems(rel, text):
    found = []
    for event, words in (("pull_request", "pull requests into"), ("push", "pushes to")):
        branches, at = trigger_branches(text, event)
        others = [b for b in branches or [] if b != DEV]
        if others:
            found.append((at, f"runs on {words} {', '.join(others)}: list only {DEV} in its `branches:` (test and main move only by the promotion "
                              f"run, whose pushes start no workflow, and nobody opens a pull request into them)"))
    return found


def files(root):
    for current, dirs, names in os.walk(root):
        rel_dir = os.path.relpath(current, root).replace(os.sep, "/")
        dirs[:] = sorted(d for d in dirs if d not in SKIP_DIRS and not (rel_dir == ".claude" and d == "worktrees"))
        for name in sorted(names):
            if name.endswith(EXTENSIONS):
                rel = (name if rel_dir == "." else f"{rel_dir}/{name}")
                yield rel, os.path.join(current, name)


def problems(root):
    out = []
    for rel, path in files(root):
        if rel == SELF:
            continue
        try:
            with open(path, encoding="utf-8") as f:
                text = f.read()
        except (UnicodeDecodeError, OSError):
            continue
        if rel in ALLOWED:
            out.extend(f"{rel}:{number}: {problem}" for number, problem in forced_pushes(text))
            continue
        found = file_problems(rel, text) + status_problems(rel, text)
        if rel.startswith(".github/workflows/"):
            found += workflow_problems(rel, text)
        out.extend(f"{rel}:{number}: {problem}" for number, problem in found)
    return out


def main(argv):
    root = os.path.abspath(argv[1]) if len(argv) > 1 else os.path.abspath(os.path.join(os.path.dirname(__file__), ".."))
    found = problems(root)
    for line in found:
        print(line)
    if found:
        print(f"{len(found)} problem(s): test and main move only by the promotion run, workflows run for dev, and only the status page's "
              "workflow writes status (CLAUDE.md, \"Branches\"; docs/ci-lessons.md, \"The branches dev, test and main\", \"The status page\")")
        return 1
    print("no workflow or script writes test or main; every workflow's branch triggers name dev only; only the status page's workflow writes status")
    return 0


if __name__ == "__main__":
    sys.exit(main(sys.argv))
