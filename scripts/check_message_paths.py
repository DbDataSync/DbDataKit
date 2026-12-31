#!/usr/bin/env python3
"""A message a person reads names a file by its service, its server and its path in that service's folders, never by an absolute path.

Inside a container or a mount, an absolute path is not where the reader finds the file: `/etc/dbdatakit-sandbox/sandbox.yaml` in a message of the
sandbox launcher is a path in its container, and the administrator on the machine finds the file somewhere else. A message says "`sandbox.yaml` in
the settings folder of the sandbox launcher (`dbdatakit-sandbox`) on `runner-01`" instead, as `ServicePaths` in `DbDataKit.Hosting.Startup` writes it.

This reads every tracked C# file of product code (not a folder named `tests` or ending `.Tests`, not a `DbDataKit.Testing.*` library) and finds:

  * a string literal that is text (it holds a space outside its holes) with an absolute path in it: a path that starts with `/etc/`, `/var/`,
    `/opt/`, `/srv/`, `/home/`, `/root/`, `/run/`, `/usr/`, `/tmp/`, `/mnt/` or `/lib/`, a drive (`C:\\`, `D:/`), or `%ProgramData%`,
    `%ProgramFiles%`, `%LocalAppData%` or `%AppData%`, at the start of a word;
  * a hole of an interpolated text that makes a path absolute (`Path.GetFullPath(...)`, `AppContext.BaseDirectory`,
    `Environment.CurrentDirectory`, `Directory.GetCurrentDirectory()`), or that names a string constant holding an absolute path
    (`{HostSigner.SocketPath}`, or `{DefaultRoot}` in the file that declares it).

A message that also says where the path is passes: the reader knows which file system to look in. It says so with the words machine or host, VM and
container, outside the paths and the file names (`host.yaml` does not name the host), or with `stored on <machine>/<VM>/<container>`.

Other text that names an absolute path on purpose says why in a comment with the words `absolute path`, on its line or one of the three lines above it
(a shell command the code runs inside a container, a file of the operating system where the person runs the command); a string constant whose
declaration has such a comment is not counted either.

A string without a space outside its holes is a value, not text (`"/etc/dbdatakit"` as a constant, `$"/var/lib/dbdatakit/{name}"`), and is not
read. Raw string literals (`\"\"\"...\"\"\"`) hold
file contents and scripts the code writes, and are not read either. Comments are skipped. A structured log field may hold the real path
(`logger.LogWarning("The file {Path} is not readable.", path)`): its template has no absolute path and no hole.

The messages found when the check was added are in `scripts/message_paths_baseline.txt`, one `path: count` per line: a file may hold up to that
many. The baseline only shrinks: a file with more fails the check, naming each line, and a file with fewer fails it too, so the line is lowered or
deleted in the commit that fixes them.

Design: docs/error-handling.md#a-message-names-a-file-by-its-service
Run from anywhere: python3 -I scripts/check_message_paths.py [root]
"""
import os
import re
import sys

sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))
import repo_files  # noqa: E402

BASELINE = "scripts/message_paths_baseline.txt"

# an absolute path at the start of a word: after the start of the text, a space or a quoting or opening character
ABSOLUTE = re.compile(
    r"(?:^|(?<=[\s'`\"(\[=:,]))"
    r"(?:/(?:etc|var|opt|srv|home|root|run|usr|tmp|mnt|lib)/"
    r"|[A-Za-z]:[\\/]"
    r"|%(?:ProgramData|ProgramFiles|LocalAppData|AppData)%)",
    re.I)
# a hole that turns a path into an absolute one
ABSOLUTE_HOLE = re.compile(r"\bPath\.GetFullPath\s*\(|\bAppContext\.BaseDirectory\b|\bEnvironment\.CurrentDirectory\b|\bDirectory\.GetCurrentDirectory\s*\(")
CONSTANT = re.compile(
    r"\b(?:const\s+string|static\s+readonly\s+string)\s+(?P<name>[A-Za-z_][A-Za-z0-9_]*)\s*=\s*@?\"(?P<value>[^\"]*)\"")
CLASS = re.compile(r"\b(?:class|record|struct|interface)\s+(?P<name>[A-Za-z_][A-Za-z0-9_]*)")
MARK = re.compile(r"(?://|/\*|\*).*\babsolute path\b", re.I)
LOOK_BACK = 3
HOLE_NAME = re.compile(r"^\s*(?:(?P<owner>[A-Za-z_][A-Za-z0-9_]*)\.)?(?P<name>[A-Za-z_][A-Za-z0-9_]*)\s*(?:[,:].*)?$", re.S)


def is_product_source(path):
    if not path.endswith(".cs"):
        return False
    parts = path.split("/")
    folders = parts[:-1]
    if any(p in ("bin", "obj", "node_modules") for p in folders):
        return False
    if any(p == "tests" or p.endswith(".Tests") or p.startswith("DbDataKit.Testing.") for p in folders):
        return False
    return parts[0] not in ("scripts", "testenv")


class Literal:
    """A string literal: its first line, its text outside the holes, its holes' code, and whether it is a raw string."""

    def __init__(self, line, raw):
        self.line = line
        self.raw = raw
        self.text = []
        self.holes = []


def literals(text):
    """Every string literal of C# source, comments and character literals skipped; holes of interpolated strings are read for strings too."""
    found = []
    n = len(text)

    def line_at(i):
        return text.count("\n", 0, i) + 1

    def scan(i, end_chars=""):
        """Read code from i until one of end_chars at depth 0 (a hole's end); returns the offset of that character (or n)."""
        depth = 0
        while i < n:
            c = text[i]
            if c in end_chars and depth == 0:
                return i
            if c in "([{":
                depth += 1
            elif c in ")]}":
                depth -= 1
            if text.startswith("//", i):
                j = text.find("\n", i)
                i = n if j < 0 else j
                continue
            if text.startswith("/*", i):
                j = text.find("*/", i + 2)
                i = n if j < 0 else j + 2
                continue
            if c == "'":
                j = i + 1
                while j < n and text[j] != "'":
                    j += 2 if text[j] == "\\" else 1
                i = j + 1
                continue
            if c == '"' or (c in "$@" and re.match(r"[$@]+\"", text[i:i + 6])):
                i = string(i)
                continue
            i += 1
        return n

    def string(i):
        start = i
        dollars = 0
        verbatim = False
        while i < n and text[i] in "$@":
            if text[i] == "$":
                dollars += 1
            else:
                verbatim = True
            i += 1
        quotes = 0
        while i + quotes < n and text[i + quotes] == '"':
            quotes += 1
        if quotes >= 3:
            literal = Literal(line_at(start), raw=True)
            end = text.find('"' * quotes, i + quotes)
            end = n if end < 0 else end
            literal.text.append(text[i + quotes:end])
            found.append(literal)
            return min(n, end + quotes)
        literal = Literal(line_at(start), raw=False)
        found.append(literal)
        i += 1
        if quotes == 2 and not dollars:
            return i + 1
        part = []
        while i < n:
            c = text[i]
            if verbatim:
                if c == '"':
                    if i + 1 < n and text[i + 1] == '"':
                        part.append('"')
                        i += 2
                        continue
                    break
            else:
                if c == "\\":
                    part.append(text[i:i + 2])
                    i += 2
                    continue
                if c in '"\n':
                    break
            if dollars and c == "{":
                if i + 1 < n and text[i + 1] == "{":
                    part.append("{")
                    i += 2
                    continue
                end = scan(i + 1, "}")
                literal.holes.append(text[i + 1:end])
                part.append("\0")
                i = end + 1
                continue
            if dollars and c == "}" and i + 1 < n and text[i + 1] == "}":
                part.append("}")
                i += 2
                continue
            part.append(c)
            i += 1
        literal.text.append("".join(part))
        return i + 1

    scan(0)
    return found


def marked(lines, line):
    """Whether line `line` (1-based) or one of the LOOK_BACK lines above it has a comment that says why it names an absolute path."""
    return any(MARK.search(l) for l in lines[max(0, line - 1 - LOOK_BACK):line])


def absolute_constants(texts):
    """{(class, name)} and {(path, name)} of the string constants that hold an absolute path, from every file's text."""
    by_class, by_file = set(), set()
    for path, text in texts.items():
        classes = [(m.start(), m.group("name")) for m in CLASS.finditer(text)]
        lines = text.splitlines()
        for m in CONSTANT.finditer(text):
            if not ABSOLUTE.match(m.group("value")) or marked(lines, text.count("\n", 0, m.start()) + 1):
                continue
            owner = None
            for offset, name in classes:
                if offset < m.start():
                    owner = name
            if owner:
                by_class.add((owner, m.group("name")))
            by_file.add((path, m.group("name")))
    return by_class, by_file


# the three words a message that shows an absolute path places it with: the machine, the VM and the container
PLACES = (re.compile(r"\b(?:host|machine|server)\b", re.I), re.compile(r"\bVM\b"), re.compile(r"\bcontainer\b", re.I))
PATH_WORD = re.compile(r"\S*[/\\]\S*")
# a name with a dot in it (a file such as host.yaml, a host name): not a word that places a path
DOTTED_WORD = re.compile(r"[\w-]+(?:\.[\w-]+)+")
# the short form: `stored on db-01/dbdatakit/dbdatakit-gateway`, the machine, the VM and the container
STORED_ON = re.compile(r"\bstored on\s+[^\s/\\()]+/[^\s/\\()]+/[^\s/\\(),;]+", re.I)


def says_where(words):
    """Whether a message names the machine, the VM and the container: in words, paths and file names left out, or as `stored on <machine>/<VM>/<container>`."""
    if STORED_ON.search(words):
        return True
    rest = DOTTED_WORD.sub(" ", PATH_WORD.sub(" ", words))
    return all(place.search(rest) for place in PLACES)


def check_text(path, text, by_class=frozenset(), by_file=frozenset()):
    """['path:line: ...'] for every message of one file that names a file by an absolute path."""
    problems = []
    lines = text.splitlines()
    for literal in literals(text):
        if literal.raw or marked(lines, literal.line):
            continue
        words = "".join(literal.text)
        if " " not in words or says_where(words):
            continue
        match = ABSOLUTE.search(words)
        if match:
            shown = words[match.start():match.start() + 60]
            problems.append(f"{path}:{literal.line}: the message names `{shown.split()[0]}`, an absolute path; name the file by its service's folder")
            continue
        for hole in literal.holes:
            name = HOLE_NAME.match(hole)
            constant = name and ((name.group("owner"), name.group("name")) in by_class if name.group("owner")
                                 else (path, name.group("name")) in by_file)
            if ABSOLUTE_HOLE.search(hole) or constant:
                problems.append(f"{path}:{literal.line}: the message shows `{{{hole.strip()}}}`, an absolute path; name the file by its service's folder")
                break
    return problems


def load_baseline(root):
    """{path: allowed count}; lines starting with # and blank lines are comments."""
    result = {}
    full = os.path.join(root, *BASELINE.split("/"))
    if not os.path.exists(full):
        return result
    with open(full, encoding="utf-8") as f:
        for number, line in enumerate(f, 1):
            line = line.strip()
            if not line or line.startswith("#"):
                continue
            name, _, count = line.rpartition(":")
            if not name or not count.strip().isdigit():
                raise ValueError(f"{BASELINE}:{number}: expected `path: count`, got `{line}`")
            result[name.strip()] = int(count)
    return result


def findings(root, files=None):
    """{path: [problem, ...]} for every product C# file with a message that names an absolute path."""
    texts = {}
    for path in sorted(files if files is not None else repo_files.list_files(root)):
        if not is_product_source(path):
            continue
        try:
            with open(os.path.join(root, *path.split("/")), encoding="utf-8-sig", errors="replace") as f:
                texts[path] = f.read()
        except OSError:
            continue
    by_class, by_file = absolute_constants(texts)
    found = {}
    for path, text in texts.items():
        problems = check_text(path, text, by_class, by_file)
        if problems:
            found[path] = problems
    return found


def check(root, files=None):
    """Returns (problems, tolerated): problems fail the check; tolerated is what the baseline still allows."""
    baseline = load_baseline(root)
    found = findings(root, files)
    problems, tolerated = [], []
    for path, lines in sorted(found.items()):
        allowed = baseline.get(path, 0)
        if len(lines) > allowed:
            if allowed:
                problems.append(f"{path}: {len(lines)} messages with an absolute path, the baseline allows {allowed}:")
            problems.extend(lines)
        elif len(lines) < allowed:
            problems.append(f"{path}: {len(lines)} messages with an absolute path left, the baseline says {allowed}; lower it in {BASELINE}")
        else:
            tolerated.append(f"{path}: {len(lines)} (baseline)")
    for path in sorted(set(baseline) - set(found)):
        problems.append(f"{path}: no message with an absolute path left, the baseline says {baseline[path]}; delete its line in {BASELINE}")
    return problems, tolerated


def main(argv):
    root = os.path.abspath(argv[1]) if len(argv) > 1 else os.path.abspath(os.path.join(os.path.dirname(__file__), ".."))
    problems, tolerated = check(root)
    for p in problems:
        print(p)
    if problems:
        print(f"{len(problems)} problem(s): a message names a file by its service, its server and its path in that service's folders "
              "(docs/error-handling.md)")
        return 1
    print(f"check_message_paths: no message names an absolute path outside the baseline ({len(tolerated)} file(s) in it).")
    return 0


if __name__ == "__main__":
    sys.exit(main(sys.argv))
