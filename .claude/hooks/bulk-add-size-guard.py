#!/usr/bin/env python3
"""PreToolUse hook for Bash: refuses a bulk `git add` or `git commit -a` that would stage a file over LIMIT_BYTES.

A large file staged by accident (a build output, a database, a downloaded archive) is cheap to unstage and expensive to remove once a commit with
it is pushed. So the hook reads the command and, for each `git add` and `git commit` in it:

- `git add`: runs the same `git add` with `--dry-run` in the folder the command would run it in, and refuses when a file it would stage (new or
  changed; a deletion is never refused) is over the limit and the command did not name that file by its path. `-A`, `--all`, `-u`, `--update`,
  `.`, a folder and a glob are bulk forms; `git add path/to/big.bin` names the file, so it is never refused;
- `git commit` with `-a` or `--all` (also `-am`, `-qa` and other short-option clusters with an `a` before a letter that takes a value): refuses when a
  tracked file it would stage is changed in the work tree and over the limit. A commit of what is already staged is never refused.

The folder is the hook's cwd (the payload's `cwd`), changed by each `cd <dir>`/`pushd <dir>` part before the git part, then by git's own `-C`.
The command is split into parts by the parser of protect-reference-docs.py beside this file, so quotes, heredocs and $(...) are read the same way.

Refusing prints each file with its size on stderr and exits 2; Claude Code then does not run the command. To stage such a file on purpose, add it
by its path. The hook allows (exit 0) whenever it cannot tell what would be staged: a `cd` to a variable or to `-`, a folder that does not exist yet
(an earlier part may create it), interactive adds (-p, -i, -e), --pathspec-from-file, a git command that fails or times out, an unreadable payload.
Being wrong that way costs one large file to unstage by hand; blocking normal work for a parsing gap would cost more.
"""
import importlib.util
import json
import os
import subprocess
import sys

LIMIT_BYTES = 102400  # 100 KB
GIT_TIMEOUT_SECONDS = 15

_PARSER_PATH = os.path.join(os.path.dirname(os.path.abspath(__file__)), "protect-reference-docs.py")


def _load_parser():
    spec = importlib.util.spec_from_file_location("protect_reference_docs", _PARSER_PATH)
    module = importlib.util.module_from_spec(spec)
    spec.loader.exec_module(module)
    return module


class Unknown(Exception):
    """The hook cannot tell what the command would stage; the command is allowed."""


# git's global options that take a value as the next word.
GIT_GLOBAL_WITH_VALUE = {"-C", "-c", "--git-dir", "--work-tree", "--namespace", "--exec-path", "--config-env", "--super-prefix"}
# git add options that take a value as the next word.
ADD_WITH_VALUE = {"--chmod", "--pathspec-from-file"}
ADD_INTERACTIVE = {"-p", "--patch", "-i", "--interactive", "-e", "--edit"}
# git commit short options that take a value: the rest of a cluster after one of them is that value (`-ma` is the message "a").
COMMIT_SHORT_WITH_VALUE = set("mFCctSu")
COMMIT_LONG_WITH_VALUE = {"--message", "--file", "--reuse-message", "--reedit-message", "--fixup", "--squash", "--author", "--date",
                          "--template", "--cleanup", "--trailer", "--pathspec-from-file"}


def split_git(args):
    """git's global options (kept to pass on), the subcommand and its arguments."""
    globals_, i = [], 0
    while i < len(args) and args[i].startswith("-"):
        a = args[i]
        globals_.append(a)
        if a in GIT_GLOBAL_WITH_VALUE and i + 1 < len(args):
            globals_.append(args[i + 1])
            i += 1
        i += 1
    if i >= len(args):
        return globals_, "", []
    return globals_, args[i], args[i + 1:]


def git_dir_of(cwd, globals_):
    """The folder git runs in after its -C options."""
    folder = cwd
    for k, a in enumerate(globals_):
        if a == "-C" and k + 1 < len(globals_):
            folder = os.path.join(folder, os.path.expanduser(globals_[k + 1]))
    return folder


def run_git(cwd, args):
    try:
        done = subprocess.run(["git", *args], cwd=cwd, capture_output=True, timeout=GIT_TIMEOUT_SECONDS)
    except (OSError, subprocess.SubprocessError) as e:
        raise Unknown(f"git {' '.join(args[:3])}: {e}") from e
    if done.returncode != 0:
        raise Unknown(f"git {' '.join(args[:3])} exited {done.returncode}: {done.stderr.decode(errors='replace').strip()}")
    return done.stdout.decode("utf-8", errors="surrogateescape")


def add_paths(args):
    """The pathspecs a git add names, or None for an add the hook does not read (interactive, from a file)."""
    paths, i, options_over = [], 0, False
    while i < len(args):
        a = args[i]
        if options_over or not a.startswith("-") or a == "-":
            paths.append(a)
        elif a == "--":
            options_over = True
        elif a in ADD_INTERACTIVE or a.startswith("--pathspec-from-file"):
            return None
        elif a in ADD_WITH_VALUE:
            i += 1
        i += 1
    return paths


def commit_all(args):
    """Whether a git commit's options include -a / --all."""
    i = 0
    while i < len(args):
        a = args[i]
        if a == "--":
            return False
        if a == "--all":
            return True
        if a.startswith("--"):
            if a in COMMIT_LONG_WITH_VALUE:
                i += 1
        elif a.startswith("-") and len(a) > 1:
            for k, letter in enumerate(a[1:]):
                if letter == "a":
                    return True
                if letter in COMMIT_SHORT_WITH_VALUE:
                    if k == len(a) - 2 and letter in "mFCct":
                        i += 1  # the value is the next word
                    break
        i += 1
    return False


def size_of(top, rel):
    try:
        return os.lstat(os.path.join(top, rel)).st_size
    except OSError:
        return 0  # gone or unreadable: nothing large to stage


def staged_by_add(folder, globals_, args):
    """(work tree root, files the add would stage) or None when it stages nothing the hook reads."""
    paths = add_paths(args)
    if paths is None:
        return None
    top = run_git(folder, [*globals_, "rev-parse", "--show-toplevel"]).strip()
    out = run_git(folder, [*globals_, "add", "--dry-run", *args])
    named = {os.path.normpath(os.path.join(folder, os.path.expanduser(p))) for p in paths}
    files = []
    for line in out.splitlines():
        if line.startswith("add '") and line.endswith("'"):
            rel = line[5:-1]
            if os.path.normpath(os.path.join(top, rel)) not in named:
                files.append(rel)
    return top, files


def staged_by_commit_all(folder, globals_):
    top = run_git(folder, [*globals_, "rev-parse", "--show-toplevel"]).strip()
    out = run_git(folder, [*globals_, "diff", "--name-only", "--no-renames", "--diff-filter=d", "-z"])
    return top, [p for p in out.split("\0") if p]


def large_files(command, cwd, parser=None):
    """The (path, size) of each file over the limit that a bulk add or commit -a in the command would stage."""
    parser = parser or _load_parser()
    found = []
    folder = cwd
    for part in parser.split_parts(command):
        name, args, _ = parser.command_of(part.words)
        if name in ("cd", "pushd"):
            target = next((a for a in args if not a.startswith("-")), "~")
            if "$" in target or "`" in target:
                raise Unknown(f"cd to {target}")
            folder = os.path.normpath(os.path.join(folder, os.path.expanduser(target)))
            continue
        if name != "git":
            continue
        globals_, sub, sub_args = split_git(args)
        if sub not in ("add", "commit"):
            continue
        git_folder = git_dir_of(folder, globals_)
        if not os.path.isdir(git_folder):
            raise Unknown(f"{git_folder} does not exist yet")
        if sub == "add":
            result = staged_by_add(git_folder, globals_, sub_args)
        elif commit_all(sub_args):
            result = staged_by_commit_all(git_folder, globals_)
        else:
            result = None
        if result is None:
            continue
        top, files = result
        for rel in files:
            size = size_of(top, rel)
            if size > LIMIT_BYTES:
                found.append((os.path.join(top, rel), size))
    return found


def message(found):
    lines = [f"Refused: this command would stage {len(found)} file(s) over {LIMIT_BYTES // 1024} KB without naming them:"]
    lines += [f"  {path} ({size:,} bytes)" for path, size in found]
    lines.append("If a file belongs in the repository, stage it by its path (git add <path>) and run the rest again. "
                 "Otherwise add it to .gitignore or delete it.")
    return "\n".join(lines)


def main():
    try:
        payload = json.load(sys.stdin)
    except ValueError:
        return 0
    if payload.get("tool_name") != "Bash":
        return 0
    command = str((payload.get("tool_input") or {}).get("command", ""))
    if "git" not in command:
        return 0
    cwd = payload.get("cwd") or os.getcwd()
    try:
        found = large_files(command, cwd)
    except Exception as e:  # Unknown, or a parsing gap in this hook: either way it must never stop normal work
        print(f"bulk-add-size-guard: allowed without a check: {type(e).__name__}: {e}", file=sys.stderr)
        return 0
    if not found:
        return 0
    print(message(found), file=sys.stderr)
    return 2


if __name__ == "__main__":
    sys.exit(main())
