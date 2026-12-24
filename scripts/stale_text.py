#!/usr/bin/env python3
"""List the text that may still name something a range of commits removed or renamed.

A worker runs it on its branch before its pull request merges; the session's scheduled check runs it over what merged into dev since the commit in
scripts/stale-text-checked.txt (docs/agent-workflow.md, "Text that names what changed"). It never fails: a mention is not always wrong, so a person
or an agent reads each line it prints and fixes the text that is out of date. It is not one of the repository checks and CI does not run it.

  python3 -I scripts/stale_text.py                         the commits of this branch: origin/dev..HEAD
  python3 -I scripts/stale_text.py <base>..<head>          any range
  python3 -I scripts/stale_text.py --since-checked         <the commit in scripts/stale-text-checked.txt>..HEAD
  python3 -I scripts/stale_text.py --since-checked --record   the same, then writes HEAD's commit into that file (commit it)

What counts as gone: a name on a removed line of a code or configuration file in the range (a class, a method, a setting key, a route, a command,
a namespace) that no longer appears in any code line of the working tree, and the path of a file or folder the range deleted or renamed that no
longer exists. Plain lowercase words, capitalised single words and the common product names in COMMON are never names, so prose words do not count.

Where it looks: every Markdown file (docs, READMEs, planning subjects, agent and skill files) and the comments of code files. It leaves out the
files that record history on purpose (HISTORY): the release notes and the CI logs, and the work-in-progress files under planning/wip/.

Each line that mentions something gone is printed once, as `path:line: <name> (<commit>), ...: <the line>`, in the order of the files; then a
count and the commits that removed the names.
Exit code 0, or 2 when the arguments or git fail.
"""
import os
import re
import subprocess
import sys

SCRIPTS = os.path.dirname(os.path.abspath(__file__))
ROOT = os.path.dirname(SCRIPTS)
sys.path.insert(0, SCRIPTS)
import repo_files  # noqa: E402

CHECKED = "scripts/stale-text-checked.txt"
DEFAULT_RANGE = "origin/dev..HEAD"

# Files that name old things on purpose: release notes, the CI logs, and work in progress. A path ending in '/' is a folder.
HISTORY = ("docs/release-notes/", "docs/release-notes-pending.md", "docs/ci-failures.md", "docs/ci-flakes.md", "planning/wip/")

# Comment syntax by file suffix (or file name): (line marker, block open, block close). Markdown is all text; every other file is all code.
SLASH = ("//", "/*", "*/")
HASH = ("#", None, None)
PYTHON = ("#", '"""', '"""')
XML = (None, "<!--", "-->")
COMMENTS = {
    ".cs": SLASH, ".ts": SLASH, ".tsx": SLASH, ".js": SLASH, ".jsx": SLASH, ".mjs": SLASH, ".cjs": SLASH, ".css": SLASH, ".scss": SLASH,
    ".py": PYTHON, ".sh": HASH, ".ps1": HASH, ".psm1": HASH, ".yml": HASH, ".yaml": HASH, ".toml": HASH, ".gitignore": HASH,
    "Dockerfile": HASH, ".csproj": XML, ".props": XML, ".targets": XML, ".xml": XML, ".html": XML, ".slnx": XML, ".razor": XML,
}
# Files whose removed lines are read for names: the ones with a comment syntax above, and configuration with none.
CONFIG = (".json", ".slnf", ".sql")
TEXT = ".md"

# Words that look like names but are product, language or format names used in prose.
COMMON = frozenset("""
GitHub GitLab JavaScript TypeScript PostgreSQL MySQL MariaDB SQLite DuckDB OAuth NuGet PowerShell OpenBao OpenID LDAP YAML JSON HTTP HTTPS
macOS iOS README TODO FIXME XUnit xUnit DbDataKit DbDataSync DbDataBuild DbDataStore DbDataGateway DbDataRunner DbDataWorkspace DbDataHost
DbDataSandbox DbDataOdbcProxy ODBC SQL CI UTC URL URLs API APIs UTF
""".split())

_IDENT = re.compile(r"(?<![\w.-])[A-Za-z_][A-Za-z0-9_]*(?![\w])")
_KEBAB = re.compile(r"(?<![\w.-])(?:--)?[a-z][a-z0-9]*(?:-[a-z0-9]+)+(?![\w-])")
_DOTTED = re.compile(r"(?<![\w.])[A-Z][A-Za-z0-9]*(?:\.[A-Z][A-Za-z0-9]*)+(?![\w])")
_ROUTE = re.compile(r"(?<![\w/])/(?:api|v\d)/[A-Za-z0-9_{}/.-]+")
_PATHWORD = re.compile(r"[\w./-]+")
_HUNK = re.compile(r"^@@ ")


def tokens(text):
    """Every name-shaped token in a piece of text: identifiers, dotted names (namespaces), kebab names (commands, flags with their "--")
    and API routes."""
    found = set(_IDENT.findall(text))
    found.update(_KEBAB.findall(text))
    for dotted in _DOTTED.findall(text):  # and each shorter prefix, so `A.B.C.Process(...)` in the code keeps a doc's `A.B.C` from counting as gone
        parts = dotted.split(".")
        found.update(".".join(parts[:i]) for i in range(2, len(parts) + 1))
    found.update(r.rstrip("/.") for r in _ROUTE.findall(text))
    return found


def distinctive(name):
    """True when a token is specific enough to be a name a doc would quote: an inner capital, an underscore, a dot, a route or a kebab name."""
    if name in COMMON or len(name) < 4:
        return False
    if name.startswith("/") or "." in name:
        return True
    if "-" in name:
        # a flag (--state-engine), a program (dbdatakit-console) or a name of three or more parts (orders-run-started);
        # two-part words such as "follow-up" and "built-in" are English
        return name.startswith(("--", "dbdata")) or name.count("-") >= 2
    if "_" in name.strip("_"):
        return any(c.isalpha() for c in name)
    return any(c.isupper() for c in name[1:]) and any(c.islower() for c in name)


def syntax(path):
    """The comment syntax of a file, or None: a Markdown file is all text, a file with no syntax listed is all code."""
    name = path.rsplit("/", 1)[-1]
    if name.startswith("Dockerfile"):
        return COMMENTS["Dockerfile"]
    suffix = os.path.splitext(name)[1] or name
    return COMMENTS.get(suffix)


class Splitter:
    """Splits the lines of one file into (code, comment), keeping track of block comments across lines."""

    def __init__(self, path):
        self.marker, self.open, self.close = syntax(path) or (None, None, None)
        self.in_block = False

    def split(self, line):
        if self.in_block:
            end = line.find(self.close)
            if end >= 0:
                self.in_block = False
            return "", line
        stripped = line.lstrip()
        if self.marker and stripped.startswith(self.marker):
            return "", line
        if self.marker == "//" and stripped.startswith("*"):  # the inside of a /* */ or /** */ block whose start this hunk does not show
            return "", line
        if self.open:
            # a C-style block counts only where a line starts with it: "/*" inside a string ("db/*") is common, a block after code is rare
            start = line.find(self.open) if self.open != "/*" or stripped.startswith("/*") else -1
            if start >= 0:
                end = line.find(self.close, start + len(self.open))
                if end < 0:
                    self.in_block = True
                return line[:start], line[start:]
        if self.marker:
            trailing = line.find(" " + self.marker + " ")
            if trailing >= 0:
                return line[:trailing], line[trailing:]
        return line, ""


def git(root, *args):
    return subprocess.run(["git", "-C", root, *args], capture_output=True, text=True, encoding="utf-8", errors="replace", check=True).stdout


def is_history(path):
    return any(path == h or (h.endswith("/") and path.startswith(h)) for h in HISTORY)


def removed(root, rev_range):
    """What the range removed: ({name: commit}, {path: commit}) for each removed code name and deleted or renamed path, the newest commit that
    removed it. Commits brought in by merges count; merge commits themselves do not."""
    out = git(root, "log", "--no-merges", "--format=@@commit %h %s", "-p", "--unified=0", "--no-color", "--no-ext-diff", "-M", rev_range)
    names, paths = {}, {}
    commit, path, splitter, reading, in_hunk = None, None, None, False, False
    for line in out.splitlines():
        if line.startswith("@@commit "):
            commit, path, reading, in_hunk = line[len("@@commit "):], None, False, False
        elif line.startswith("diff --git "):
            path, reading, in_hunk = None, False, False
        elif in_hunk:
            if _HUNK.match(line):
                if splitter:
                    splitter.in_block = False
            elif reading and line.startswith("-"):
                code, _comment = splitter.split(line[1:])
                for name in tokens(code):
                    if distinctive(name):
                        names.setdefault(name, commit)
        elif line.startswith("rename from "):
            paths.setdefault(line[len("rename from "):], commit)
        elif line.startswith("--- "):
            path = line[len("--- a/"):] if line.startswith("--- a/") else None
            reading = bool(path) and not path.endswith(TEXT) and (syntax(path) is not None or path.endswith(CONFIG))
            splitter = Splitter(path) if reading else None
        elif line.startswith("+++ "):
            if line == "+++ /dev/null" and path:
                paths.setdefault(path, commit)
        elif _HUNK.match(line):
            in_hunk = True
            if splitter:
                splitter.in_block = False
    return names, paths


def scan(root, files):
    """(the tokens of every code line, [(path, line number, text line)] of every Markdown line and code comment outside HISTORY)."""
    code_tokens, text_lines = set(), []
    for path in files:
        if is_history(path):
            continue
        try:
            with open(os.path.join(root, path), encoding="utf-8") as f:
                lines = f.read().splitlines()
        except (UnicodeDecodeError, OSError):
            continue  # a binary file or one that went away holds no text to read
        if path.endswith(TEXT):
            text_lines.extend((path, i, line) for i, line in enumerate(lines, 1))
            continue
        splitter, code = Splitter(path), []
        for i, line in enumerate(lines, 1):
            code_part, comment = splitter.split(line)
            code.append(code_part)
            if comment:
                text_lines.append((path, i, line))
        code_tokens.update(tokens("\n".join(code)))
    return code_tokens, text_lines


def find(root, rev_range):
    """The lines that mention what the range removed: sorted [(path, line number, {name: commit}, text line)], one entry per line. A name
    inside another name the same line mentions (the folder or the file name of a deleted path) is left out."""
    names, paths = removed(root, rev_range)
    files = repo_files.list_files(root)
    present = set(files)
    folders = {folder for f in files for folder in _parents(f)}
    basenames = {f.rsplit("/", 1)[-1] for f in files}
    code_tokens, text_lines = scan(root, files)

    gone = {n: c for n, c in names.items() if n not in code_tokens}
    for path, commit in paths.items():
        if path in present or is_history(path):
            continue
        gone.setdefault(path, commit)
        base = path.rsplit("/", 1)[-1]
        if "." in base and len(base) >= 6 and base not in basenames:
            gone.setdefault(base, commit)
        for folder in _parents(path):
            if "/" in folder and folder not in folders and not is_history(folder + "/"):
                gone.setdefault(folder, commit)

    mentions = []
    for path, number, line in text_lines:
        found = tokens(line).intersection(gone) | _paths_in(line, gone)
        found = {n for n in found if not any(n != other and n in other for other in found)}
        if found:
            mentions.append((path, number, {n: gone[n] for n in sorted(found)}, line.strip()))
    return mentions


def _paths_in(line, wanted):
    """The entries of `wanted` (paths, folders and file names) that a line mentions: a path-shaped word that is one of them, ends with one after a
    '/', or starts with one before a '/'. A set lookup per piece keeps it fast with hundreds of deleted files."""
    found = set()
    for word in _PATHWORD.findall(line):
        word = word.rstrip("./")
        if "/" not in word and "." not in word:
            continue
        if word in wanted:
            found.add(word)
        cuts = [i for i, c in enumerate(word) if c == "/"]
        found.update(word[i + 1:] for i in cuts if word[i + 1:] in wanted)
        found.update(word[:i] for i in cuts if word[:i] in wanted)
    return found


def _parents(path):
    parts = path.split("/")[:-1]
    return ["/".join(parts[:i]) for i in range(1, len(parts) + 1)]


def read_checked(root):
    with open(os.path.join(root, CHECKED), encoding="utf-8") as f:
        for line in f:
            line = line.strip()
            if line and not line.startswith("#"):
                return line
    raise ValueError(f"{CHECKED} holds no commit")


def write_checked(root, commit):
    path = os.path.join(root, CHECKED)
    with open(path, encoding="utf-8") as f:
        head = [line for line in f if line.startswith("#")]
    with open(path, "w", encoding="utf-8") as f:
        f.writelines(head)
        f.write(commit + "\n")


def main(argv, root=ROOT, out=sys.stdout):
    args = list(argv)
    since, record = "--since-checked" in args, "--record" in args
    args = [a for a in args if a not in ("--since-checked", "--record")]
    if len(args) > 1 or (args and since) or (record and not since) or any(a.startswith("-") for a in args):
        print("stale_text: usage: stale_text.py [<base>..<head>] | --since-checked [--record]; see the top of scripts/stale_text.py", file=out)
        return 2
    try:
        rev_range = f"{read_checked(root)}..HEAD" if since else (args[0] if args else DEFAULT_RANGE)
        mentions = find(root, rev_range)
        head = git(root, "rev-parse", rev_range.split("..", 1)[1] or "HEAD").strip()
    except (OSError, ValueError, subprocess.CalledProcessError) as error:
        detail = getattr(error, "stderr", "") or ""
        print(f"stale_text: {error} {detail.strip()}".rstrip(), file=out)
        return 2
    commits = set()
    for path, number, found, line in mentions:
        short = line if len(line) <= 160 else line[:157] + "..."
        named = ", ".join(f"{name} ({commit.split(' ', 1)[0]})" for name, commit in found.items())
        commits.update(found.values())
        print(f"{path}:{number}: {named}: {short}", file=out)
    if mentions:
        print(f"stale_text: {len(mentions)} lines name something gone in {rev_range} (removed by {len(commits)} commit{'s' if len(commits) != 1 else ''}); "
              f"read each line and fix the text that is out of date", file=out)
    else:
        print(f"stale_text: no line names something gone in {rev_range}", file=out)
    for commit in sorted(commits):
        print(f"  {commit}", file=out)
    if record:
        write_checked(root, head)
        print(f"stale_text: recorded {head} in {CHECKED}", file=out)
    return 0


if __name__ == "__main__":
    sys.exit(main(sys.argv[1:]))
