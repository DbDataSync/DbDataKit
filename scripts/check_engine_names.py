#!/usr/bin/env python3
"""One set of engine names: product code never spells a database engine's name in a string of its own.

The names of the engines (`sqlserver`, `postgres`, `duckdb`, `odbc`, `flightsql`, ...) and their aliases (`mssql`, `postgresql`, ...) are the
constants of `EngineNames` in `Shared/src/DbDataKit.Dialect.Abstractions/EngineNames.cs`, and that file is the only one where they are written as
strings. This check reads every tracked C# file of product code and fails, naming the file, the line and the constant to use, for a string
literal whose whole text is one of those names, spelt exactly (lower case). A word for people ("SQL Server", "Oracle") is not a name and passes,
and so does a name inside a longer string ("engine: sqlserver").

Product code is every `.cs` file under a `src` folder, except the test-support libraries (a project whose name has a `.Testing` part, such as
`DbDataKit.Testing.State`) and the one file of the constants. Tests are not checked: a test may spell a name to prove what it means.

The file is read as C#: comments, verbatim strings (`@"..."`), raw strings (`\"\"\"...\"\"\"`), character literals and UTF-8 literals (`"..."u8`)
are skipped; the text of an interpolated string is skipped and the code in its holes is read.

The names and aliases are read from that file (`public const string X = "name";` and the `["alias"] = X` lines of `Aliases`), so a name added
there is checked from then on.
Run from anywhere: python3 -I scripts/check_engine_names.py [root]
"""
import os
import re
import subprocess
import sys

CONSTANTS = "Shared/src/DbDataKit.Dialect.Abstractions/EngineNames.cs"
_CONST = re.compile(r'public const string (\w+) = "([^"]+)";')
_ALIAS = re.compile(r'\["([^"]+)"\] = (\w+),')


def read_names(root):
    """{text: constant} for the names, and {alias: constant of its name} for the aliases, from the constants file of `EngineNames`."""
    with open(os.path.join(root, *CONSTANTS.split("/")), encoding="utf-8") as f:
        text = f.read()
    # only the class EngineNames: the file also holds other names an engine gives its own objects
    start = text.index("public static class EngineNames")
    end = text.find("\npublic static class ", start + 1)
    body = text[start:end if end > 0 else len(text)]
    names = {value: name for name, value in _CONST.findall(body)}
    by_constant = {name: value for value, name in names.items()}
    aliases = {alias: constant for alias, constant in _ALIAS.findall(body) if constant in by_constant}
    return names, aliases


def string_literals(text):
    """The plain string literals of C# source `text`: (line, value, start, end) for each `"..."` in code, including the holes of interpolated
    strings; start and end are the offsets of its quotes (end is after the closing one)."""
    out = []
    n = len(text)

    def skip_regular(j):
        # j is just after the opening quote; returns the index after the closing quote
        while j < n:
            c = text[j]
            if c == "\\":
                j += 2
                continue
            if c == '"' or c == "\n":
                return j + 1
            j += 1
        return n

    def skip_verbatim(j):
        while j < n:
            if text[j] == '"':
                if j + 1 < n and text[j + 1] == '"':
                    j += 2
                    continue
                return j + 1
            j += 1
        return n

    def skip_raw(j, quotes):
        k = text.find('"' * quotes, j)
        if k < 0:
            return n
        k += quotes
        while k < n and text[k] == '"':
            k += 1
        return k

    def code(j, hole):
        """Reads code from j. In an interpolation hole, stops at the `}` that closes it or at its format `:` and returns that index."""
        depth = 0
        while j < n:
            c = text[j]
            if text.startswith("//", j):
                k = text.find("\n", j)
                j = n if k < 0 else k
            elif text.startswith("/*", j):
                k = text.find("*/", j + 2)
                j = n if k < 0 else k + 2
            elif c == "'":
                k = j + 1
                while k < n and text[k] != "'" and text[k] != "\n":
                    k += 2 if text[k] == "\\" else 1
                j = k + 1
            elif c in "$@\"":
                k = j
                dollars, verbatim = 0, False
                while k < n and text[k] in "$@":
                    dollars += text[k] == "$"
                    verbatim = verbatim or text[k] == "@"
                    k += 1
                if k >= n or text[k] != '"':
                    # an identifier like @class, or a stray character
                    j = max(k, j + 1)
                    continue
                quotes = 0
                while k + quotes < n and text[k + quotes] == '"' and quotes < 3:
                    quotes += 1
                if quotes == 3:
                    while k + quotes < n and text[k + quotes] == '"':
                        quotes += 1
                    j = skip_raw(k + quotes, quotes)
                elif dollars:
                    j = interpolated(k + 1, verbatim)
                elif verbatim:
                    j = skip_verbatim(k + 1)
                else:
                    end = skip_regular(k + 1)
                    if not text.startswith("u8", end):
                        out.append((k, end))
                    j = end
            elif hole and c in "([{":
                depth += 1
                j += 1
            elif hole and c in ")]":
                depth -= 1
                j += 1
            elif hole and c == "}":
                if depth == 0:
                    return j
                depth -= 1
                j += 1
            elif hole and c == ":" and depth == 0 and not text.startswith("::", j) and text[j - 1] != ":":
                return j
            else:
                j += 1
        return n

    def interpolated(j, verbatim):
        """j is after the opening quote of $"..." or $@"..."; reads the holes as code and returns the index after the closing quote."""
        while j < n:
            c = text[j]
            if c == "{":
                if j + 1 < n and text[j + 1] == "{":
                    j += 2
                    continue
                j = code(j + 1, True)
                k = text.find("}", j)  # a format part runs to the closing brace
                j = n if k < 0 else k + 1
            elif c == "}":
                j += 2 if j + 1 < n and text[j + 1] == "}" else 1
            elif not verbatim and c == "\\":
                j += 2
            elif c == '"':
                if verbatim and j + 1 < n and text[j + 1] == '"':
                    j += 2
                    continue
                return j + 1
            elif not verbatim and c == "\n":
                return j
            else:
                j += 1
        return n

    code(0, False)
    return [(text.count("\n", 0, a) + 1, text[a + 1:b - 1], a, b) for a, b in out]


def tracked_files(root):
    """Relative paths ('/'), from git when `root` is a repository, else by walking it."""
    if os.path.exists(os.path.join(root, ".git")):
        try:
            out = subprocess.run(["git", "-C", root, "ls-files", "-z", "--", "*.cs"], capture_output=True, check=True).stdout.decode("utf-8", "replace")
            return [p for p in out.split("\0") if p]
        except (OSError, subprocess.CalledProcessError):
            pass
    files = []
    for folder, dirs, names in os.walk(root):
        dirs[:] = [d for d in dirs if d not in (".git", "bin", "obj", "node_modules")]
        for name in names:
            files.append(os.path.relpath(os.path.join(folder, name), root).replace(os.sep, "/"))
    return files


def is_product_code(path):
    """A .cs file under a `src` folder that is not in a test-support project and is not the file of the constants."""
    if not path.endswith(".cs") or path == CONSTANTS:
        return False
    parts = path.split("/")
    if "src" not in parts[:-1]:
        return False
    project = parts[parts.index("src") + 1] if parts.index("src") + 1 < len(parts) - 1 else ""
    return ".Testing" not in "." + project and not project.endswith(".Testing")


def check(root):
    """Returns the list of problems: `path:line: ...`."""
    names, aliases = read_names(root)
    problems = []
    for path in sorted(tracked_files(root)):
        if not is_product_code(path):
            continue
        try:
            with open(os.path.join(root, *path.split("/")), encoding="utf-8-sig") as f:
                text = f.read()
        except (OSError, UnicodeDecodeError):
            continue
        if not any(f'"{word}"' in text for word in list(names) + list(aliases)):
            continue
        for number, value, _, _ in string_literals(text):
            if value in names:
                problems.append(f'{path}:{number}: "{value}" spells an engine name; use EngineNames.{names[value]} (DbDataKit.Dialect, {CONSTANTS})')
            elif value in aliases:
                problems.append(f'{path}:{number}: "{value}" spells an alias of an engine; use EngineNames.{aliases[value]}, or EngineNames.Aliases '
                                f'where a connection may give an alias (DbDataKit.Dialect, {CONSTANTS})')
    return problems


def main(argv):
    root = os.path.abspath(argv[1]) if len(argv) > 1 else os.path.abspath(os.path.join(os.path.dirname(__file__), ".."))
    problems = check(root)
    for p in problems:
        print(p)
    print(f"{len(problems)} problem(s)" if problems else "no engine name spelt outside EngineNames")
    return 1 if problems else 0


if __name__ == "__main__":
    sys.exit(main(sys.argv))
