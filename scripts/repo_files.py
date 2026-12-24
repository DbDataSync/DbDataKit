"""The repository's files, listed one way for every check.

A check that reads the repository lists its files here, so the folders no check should read never count: build output (bin, obj), package folders
(node_modules), git's own folder, and the agents' worktrees under `.claude/worktrees`, which are checkouts of other branches inside the main checkout.
Without this, a check run from the main checkout reports the problems of every branch an agent has checked out there.

- `list_files(root)`: the files as relative paths with '/' separators. When `root` is the top of a git work tree they come from
  `git ls-files --cached --others --exclude-standard`: tracked files and new files not yet added, never ignored ones (`.gitignore` lists the
  build output, the downloaded engines and `.claude/worktrees`). Otherwise (a test's temporary folder, or no git) `root` is walked with `walk`.
- `walk(top)`: `os.walk` that never enters the skipped folders, for a check that reads one folder or must see files git does not list.

A check that must read a file git ignores walks the folder itself and says why in a comment.
"""
import os
import subprocess
import sys

# Folder names that are never read, at any depth: git's folder, build output and installed packages.
SKIP_DIRS = frozenset({".git", "bin", "obj", "node_modules"})
# Folder paths that are never read, wherever they lie: the agents' worktrees (other branches' copies of the repository). Named here only.
SKIP_PATHS = (".claude/worktrees",)


def is_skipped(rel_dir):
    """True when a folder (relative path, '/') is one no check reads, or lies inside one."""
    parts = rel_dir.split("/")
    if any(part in SKIP_DIRS for part in parts):
        return True
    return any(f"/{path}/" in f"/{rel_dir}/" for path in SKIP_PATHS)


def _skipped_child(parent, name):
    """True when the folder `name` inside `parent` (an absolute or relative path) is not entered. A worktree folder is recognised by its last two
    names, so a walk that starts below the root skips it too."""
    if name in SKIP_DIRS:
        return True
    tail = os.path.basename(os.path.normpath(parent)) + "/" + name
    return tail in SKIP_PATHS


def walk(top, skip=()):
    """`os.walk(top)`, folders sorted, never entering the skipped folders nor the folder names in `skip`."""
    extra = frozenset(skip)
    for folder, dirs, names in os.walk(top):
        dirs[:] = sorted(d for d in dirs if d not in extra and not _skipped_child(folder, d))
        yield folder, dirs, sorted(names)


def _walked(root, skip=()):
    files = []
    for folder, _dirs, names in walk(root, skip):
        for name in names:
            files.append(os.path.relpath(os.path.join(folder, name), root).replace(os.sep, "/"))
    return files


def is_repository(root):
    """True when `root` is the top of a git work tree (its `.git` is a folder, or a file in a linked worktree)."""
    return os.path.exists(os.path.join(root, ".git"))


def list_files(root, skip=()):
    """The repository's files under `root`, relative with '/' separators, sorted: from git when `root` is a repository, else by walking it.
    Folder names in `skip` are left out as well, at any depth."""
    if is_repository(root):
        try:
            out = subprocess.run(["git", "-C", root, "ls-files", "-z", "--cached", "--others", "--exclude-standard"],
                                 capture_output=True, check=True).stdout.decode("utf-8", "replace")
        except (OSError, subprocess.CalledProcessError) as error:
            print(f"git ls-files failed ({error}); walking the folder instead", file=sys.stderr)
        else:
            extra = frozenset(skip)
            found = set()
            for path in out.split("\0"):
                # a nested repository shows as its folder ("x/"); a file deleted but not yet committed is still listed by --cached
                if not path or path.endswith("/") or not os.path.isfile(os.path.join(root, path)):
                    continue
                folder = path.rpartition("/")[0]
                if folder and (is_skipped(folder) or extra.intersection(folder.split("/"))):
                    continue
                found.add(path)
            return sorted(found)
    return sorted(_walked(root, skip))
