#!/usr/bin/env python3
"""No product document, script or workflow uses a command name that plan 13 retired, or one that does not exist (slice X03), and no tracked file uses a word
of FORBIDDEN_WORDS.

Three checks over the same files, and one over every tracked file:
  1. the retired forms, listed in RETIRED with what replaced them;
  2. every `dbdatasync|dbdatakit-gateway|dbdatakit-console|dbdatastore|dbdatakit-runner|dbdatakit-workspace|dbdatabuild <words>` that is typed must be a command that exists. The commands are read from the
     sources, not listed by hand: the nouns and verbs of each product's command line (the shared ones in Shared/src, the product's own under its src) and,
     for Build, its generated command reference (DbDataBuild/docs/commands.md, which a test keeps current);
  3. no DbDataSync document says its server serves a web app at its own address (SYNC_WEB_APP): since U11 the screens are the dbdatakit console's;
  4. no tracked file (code, docs, plans, scripts; its path included) contains a word of FORBIDDEN_WORDS, in any case, alone or inside an identifier.

For checks 1 to 3, history (plans, progress logs, research, phase documents, release notes) and test fixtures are not checked, because they say what was true then. A line can
name an old or made-up form on purpose with the marker `retired-name-ok` on itself or the line above.
Run from anywhere: python3 scripts/check_docs_commands.py [root]
"""
import os
import re
import sys

SKIP_DIRS = {"node_modules", "bin", "obj", ".git", "__pycache__", "tests", "architecture", "progress", "research", "plans", "planning", "review"}  # planning/ names commands its tasks will add
SKIP_PATHS = {"docs/install.md"}  # the design planning/INSTALLER.md builds: its commands arrive with it
SKIP_FILES = {"release-notes-pending.md", "CHANGELOG.md", "review.md"}  # the pre-monorepo reviews (docs/needs-review.md)
OK_MARK = "retired-name-ok"   # a line that must name the old form on purpose (a transitional step) says so, on itself or the line above
EXTENSIONS = (".md", ".yml", ".yaml", ".ps1", ".sh", ".service", ".wxs", ".json", ".py", ".txt")

# (pattern, what to say instead). A pattern matches a command as typed or written in a unit file, a script or a workflow.
RETIRED = [
    (r"\bdbdatasync(?:\.exe)?\s+serve\b", "dbdatasync server run"),
    (r"\bdbdatasync(?:\.exe)?\s+setup\b", "dbdatasync server setup"),
    (r"\bdbdatasync(?:\.exe)?\s+config\s+(cert|secret|library|driver)\b", "dbdatasync <cert|secret|library|driver> ... (no longer under config)"),
    (r"\bdbdatakit-gateway(?:\.exe)?\s+(?:hash-password|secret\s+hash)\b", "a home token: dbdatakit-gateway identity service-account-add / token-create (Gateway has no users of its own to hash a password for)"),
    (r"\bdbdatakit-gateway(?:\.exe)?\s+protect-secret\b", "dbdatakit-gateway secret protect"),
    (r"\bdbdatakit-gateway(?:\.exe)?\s+(install|uninstall)\b", "dbdatakit-gateway service install|uninstall"),
    (r"\bdbdatakit-gateway(?:\.exe)?\s+query(?!\s+run)\b", "dbdatakit-gateway query run"),
    (r"\bdbdatakit-gateway(?:\.exe)?\s+--healthcheck\b", "dbdatakit-gateway health check"),
    (r"\bDbDataGateway(?:\.Worker)?\.exe\b", "dbdatakit-gateway.exe / dbdatagateway-worker.exe (lower case)"),
]

# Words no tracked file may contain, in any case, alone or inside an identifier, with the word to use instead.
# The service verb that checks a service's registration, account and folder permissions was renamed `service check` (as `health check`, `cert check` and
# `config check` are named), and the old name was removed from every command, type, test, comment, doc and plan instead of being kept as an alias. This
# check keeps it from coming back: a new verb, a class, a variable or a sentence naming it fails here, so it never reaches a command line or a document.
# Design: docs/install.md#commands-named-check
FORBIDDEN_WORDS = {
    "doctor": "check",
}
# Names that contain a forbidden word and are not ours: the name of another product's tool (Majorsilence Reporting's report checker).
FORBIDDEN_WORDS_ALLOWED = ["rdl-doctor"]
# The files that must name the words: this check and its tests.
FORBIDDEN_WORDS_EXEMPT = {"scripts/check_docs_commands.py", "scripts/tests/test_check_docs_commands.py"}

# What a Sync document may no longer say (slice U11, X03): the server serves no web app, its screens are the dbdatakit console's. Each pattern is a way the old claim was written,
# with what is true now. Only DbDataSync's own documents are read, and a line can name the old claim on purpose with the marker.
SYNC_WEB_APP = [
    (r"(?i)\bopen\b[^.\n]{0,24}https?://(?:localhost|127\.0\.0\.1)(?::\d+)?:(?:5080|8080)\b", "the server's address serves no web app: open the server in the console (`/servers/<id>`)"),
    (r"(?i)\b(?:dbdatasync|the server|the api)\b[^.\n]{0,40}\bserves?\s+(?!\W*no\b)[^.\n]{0,30}\b(?:web\s+(?:ui|app|console)|spa|its console|the console)\b", "the server serves no web app; its screens are the dbdatakit console's"),
    (r"/app/wwwroot|\bwwwroot/docs\b", "the image and the packages carry no wwwroot; the docs are the console's (`/docs/sync`)"),
    (r"\bsrc/DbDataSync\.Web\b", "the screens are `Shared/web/sync`"),
]

# The program each product's command line is called by, and the folder whose sources define it (the console is `dbdatakit-console`).
PRODUCTS = {
    "dbdatasync": "DbDataSync",
    "dbdatakit-gateway": "DbDataGateway",
    "dbdatakit-console": "DbDataKit",
    "dbdatastore": "DbDataStore",
    "dbdatakit-runner": "DbDataRunner",
    "dbdatakit-workspace": "DbDataWorkspace",
    "dbdatabuild": "DbDataBuild",
}
# a product whose commands are partly written in shared libraries (Build's commands, which the Workspace runs in process too): their folders under Shared/src
SHARED_SOURCES = {
    "dbdatabuild": "DbDataKit.Build.",
}
NOUN_DEF = r'new(?:\s+Noun)?\(\s*"(?P<noun>[a-z][a-z-]*)"\s*,\s*"[^"]*"\s*,\s*\['      # a noun: its name, one line of help, then its verbs
# a verb: `new Verb("run", ...` or a product's helper that makes one, `Forward(cli, "set", "one line of help", EffectClass.X, ...`
VERB_DEF = r'(?:new\s+Verb\(\s*"(?P<verb>[a-z][a-z-]*)"|\w+\((?:\w+\s*,\s*)*"(?P<verb2>[a-z][a-z-]*)"\s*,\s*"(?:[^"\\]|\\.)*"\s*,\s*EffectClass\.)'
VERB_ONLY = re.compile(VERB_DEF)
FACTORY = r'\b(?P<cls>[A-Z]\w+)\.(?P<method>[A-Z]\w*)\('                                    # a shared noun made by a call: ServerNoun.Create(...)
ONE_WORD = r'Noun\.Command\(\s*"(?P<one>[a-z][a-z-]*)"'                                          # a command of one word: Noun.Command("pair", new Verb("pair", ...
TOKENS = re.compile(f"{ONE_WORD}|{NOUN_DEF}|{VERB_DEF}|{FACTORY}")
HEAD = re.compile(r"^\s*(?:[$>]\s*|sudo\s+|(?:\.|[\w.:\\/-]*[\\/]))?$")   # what may stand before a program name for the line to be that command
LEGACY = re.compile(r"Legacy\s*=[^{]*\{([^}]*)\}")      # Sync's commands that stay outside the router
# shared verbs listed under a product's noun with a prefix: `...Verbs.Select(v => v with { Name = "state-" + v.Name ...` (the identity home's state-show, secret-export)
PREFIXED = re.compile(r'Name\s*=\s*"(?P<prefix>[a-z][a-z-]*-)"\s*\+\s*\w+\.Name')


def read(path):
    try:
        with open(path, encoding="utf-8") as f:
            return f.read()
    except (UnicodeDecodeError, OSError):
        return ""


def files(root, repository=None):
    """The files to read under root; SKIP_PATHS are relative to the repository (root unless given)."""
    for dirpath, dirnames, names in os.walk(root):
        dirnames[:] = [d for d in dirnames if d not in SKIP_DIRS]
        for name in names:
            if name in SKIP_FILES or not name.endswith(EXTENSIONS):
                continue
            if os.path.relpath(os.path.join(dirpath, name), repository or root).replace(os.sep, "/") in SKIP_PATHS:
                continue
            yield os.path.join(dirpath, name)


def cs_files(folder):
    for dirpath, dirnames, names in os.walk(folder):
        dirnames[:] = [d for d in dirnames if d not in SKIP_DIRS]
        for name in names:
            if name.endswith(".cs"):
                yield os.path.join(dirpath, name)


def shared_nouns(root):
    """'Class.Method' -> (noun, verbs) for every shared factory in Shared/src that makes a noun, or makes verbs (noun None) that a product lists under a noun of its own
    (the pairing verbs under `server`, the identity home's under `identity`)."""
    index = {}
    for path in cs_files(os.path.join(root, "Shared", "src")):
        text = read(path)
        for cls in re.finditer(r"static\s+class\s+(\w+)", text):
            for chunk in re.split(r"(?=public\s+static\s)", text[cls.end():]):
                head = re.match(r"public\s+static\s+(?:Noun|Verb\[\])\s+(\w+)\(", chunk)
                if not head:
                    continue
                if one := re.search(ONE_WORD, chunk):
                    index[f"{cls.group(1)}.{head.group(1)}"] = ("", [one.group("one")])   # a command of one word: no noun, the word alone
                    continue
                noun = re.search(NOUN_DEF, chunk)
                if noun is None and "Verb[]" not in head.group(0):   # a factory of something else
                    continue
                verbs = [m.group("verb") or m.group("verb2") for m in VERB_ONLY.finditer(chunk)]
                index[f"{cls.group(1)}.{head.group(1)}"] = (noun.group("noun") if noun else None, verbs)
    return index


def commands_of(root, product):
    """One product's commands as tuples of words: (noun, verb), (name,) for a command outside the router, Build's own from its command reference."""
    folder = os.path.join(root, PRODUCTS[product])
    shared = shared_nouns(root)
    found = set()
    sources = [os.path.join(folder, "src")]
    if product in SHARED_SOURCES and os.path.isdir(os.path.join(root, "Shared", "src")):
        sources += [os.path.join(root, "Shared", "src", name) for name in sorted(os.listdir(os.path.join(root, "Shared", "src"))) if name.startswith(SHARED_SOURCES[product])]
    for path in (p for source in sources for p in cs_files(source)):
        text = read(path)
        current = None
        for match in TOKENS.finditer(text):
            if match.group("one"):
                found.add((match.group("one"),))
                current = None
            elif match.group("noun"):
                current = match.group("noun")
            elif match.group("verb") or match.group("verb2"):
                if current:
                    found.add((current, match.group("verb") or match.group("verb2")))
            elif (key := f"{match.group('cls')}.{match.group('method')}") in shared:
                noun, verbs = shared[key]
                if noun == "":   # a command of one word
                    found.update((v,) for v in verbs)
                    continue
                if noun is not None:   # a shared noun; shared verbs alone join the noun they are listed under
                    current = noun
                if current:
                    found.update((current, v) for v in verbs)
        for prefixed in PREFIXED.finditer(text):
            # the verbs of the nearest shared factory before it, under the nearest noun before it
            before = text[:prefixed.start()]
            nouns = list(re.finditer(NOUN_DEF, before))
            factories = [m for m in re.finditer(FACTORY, before) if f"{m.group('cls')}.{m.group('method')}" in shared]
            if nouns and factories:
                verbs = shared[f"{factories[-1].group('cls')}.{factories[-1].group('method')}"][1]
                found.update((nouns[-1].group("noun"), prefixed.group("prefix") + v) for v in verbs)
        for legacy in LEGACY.findall(text):
            found.update((w,) for w in re.findall(r'"([a-z][a-z-]*)"', legacy))
    for line in read(os.path.join(folder, "docs", "commands.md")).splitlines():
        if m := re.match(r"\|\s*\[`([a-z][a-z -]*)`\]", line):
            found.add(tuple(m.group(1).split()))
    return found


def is_command(words, commands):
    """The words typed after the program name a command (words after a whole command are its arguments) or the start of one (a noun alone)."""
    return any(tuple(words[:len(c)]) == c or (len(words) < len(c) and c[:len(words)] == tuple(words)) for c in commands)


def code_of(path, lines):
    """(line number, text) of what a reader would type: all of a script or workflow, only the code spans and fences of a Markdown file."""
    if not path.endswith(".md"):
        yield from enumerate(lines, 1)
        return
    fenced = False
    for number, line in enumerate(lines, 1):
        if line.lstrip().startswith("```"):
            fenced = not fenced
        elif fenced:
            yield number, line
        else:
            for span in re.findall(r"`([^`]+)`", line):
                yield number, span


def marked(lines, number):
    return OK_MARK in lines[number - 1] or (number > 1 and OK_MARK in lines[number - 2])


def check_retired(root):
    problems = []
    compiled = [(re.compile(pattern), instead) for pattern, instead in RETIRED]
    for path in files(root):
        rel = os.path.relpath(path, root).replace(os.sep, "/")
        lines = read(path).splitlines()
        for number, line in enumerate(lines, 1):
            if marked(lines, number):
                continue
            for pattern, instead in compiled:
                if pattern.search(line):
                    problems.append(f"{rel}:{number}: a retired command name; write `{instead}`")
    return problems


def check_web_app(root):
    """No document of DbDataSync says its server serves a web app at its own address (the screens moved to the console in U11)."""
    problems = []
    compiled = [(re.compile(pattern), instead) for pattern, instead in SYNC_WEB_APP]
    sync = os.path.join(root, "DbDataSync")
    if not os.path.isdir(sync):
        return problems
    for path in files(sync, root):
        if not path.endswith(".md"):
            continue
        rel = os.path.relpath(path, root).replace(os.sep, "/")
        lines = read(path).splitlines()
        for number, line in enumerate(lines, 1):
            if marked(lines, number):
                continue
            for pattern, instead in compiled:
                if pattern.search(line):
                    problems.append(f"{rel}:{number}: says Sync serves a web app; {instead}")
    return problems


def check_exist(root):
    problems = []
    tables = {}
    for product, folder in PRODUCTS.items():
        if os.path.isdir(os.path.join(root, folder, "src")):
            tables[product] = commands_of(root, product)
            if not tables[product]:
                problems.append(f"{folder}: no command was found in its sources, so its documents cannot be checked (the reader is in scripts/check_docs_commands.py)")
    if not tables:
        return problems
    typed = re.compile(r"(?:^|[\s$\"'(=])(" + "|".join(tables) + r")(?:\.exe)?[ \t]+((?:[a-z][a-z-]*(?:[ \t]+|$)){1,3})")
    for path in files(root):
        if path.endswith(".json"):   # package manifests, schemas and generated tool lists: prose and data, not what anyone types
            continue
        rel = os.path.relpath(path, root).replace(os.sep, "/")
        lines = read(path).splitlines()
        for number, text in code_of(path, lines):
            if marked(lines, number):
                continue
            for match in typed.finditer(text):
                program, words = match.group(1), match.group(2).split()
                known_noun = any(c[0] == words[0] for c in tables[program])
                # a noun that exists with a verb that does not is wrong wherever it stands; an unknown first word only when the text starts with the program (else it is a sentence)
                if not is_command(words, tables[program]) and (known_noun or HEAD.match(text[:match.start(1)])):
                    nouns = sorted({c[0] for c in tables[program]})
                    verbs = sorted(c[1] for c in tables[program] if len(c) > 1 and c[0] == words[0])
                    hint = f"{words[0]} has: {', '.join(verbs)}" if verbs else f"it has: {', '.join(nouns)}"
                    shown = " ".join(words[:2]) if verbs else words[0]
                    problems.append(f"{rel}:{number}: `{program} {shown}` is not a command of {program} ({hint})")
    return problems


# Products whose README is the whole command reference (they are small and new): every noun of their command line must appear in it.
README_COMPLETE = ("dbdatakit-console", "dbdatastore", "dbdatakit-runner", "dbdatakit-workspace")


def check_readmes(root):
    problems = []
    for program in README_COMPLETE:
        folder = PRODUCTS[program]
        readme = os.path.join(root, folder, "README.md")
        if not os.path.isfile(readme) or not os.path.isdir(os.path.join(root, folder, "src")):
            continue
        text = read(readme)
        for noun in sorted({c[0] for c in commands_of(root, program)}):
            if not re.search(rf"\b{program}(?:\.exe)?\s+{re.escape(noun)}\b", text):
                problems.append(f"{folder}/README.md: the command line has `{program} {noun}` and the README does not show it")
    return problems


def tracked_files(root):
    """The repository's tracked files, relative to root with '/' separators: `git ls-files` when root is a git work tree, else every file under root
    (a test's folder) except the folders of SKIP_DIRS that are never tracked."""
    import subprocess
    try:
        result = subprocess.run(["git", "-C", root, "ls-files", "-z"], capture_output=True, check=True)
        if os.path.isdir(os.path.join(root, ".git")) or os.path.isfile(os.path.join(root, ".git")):
            return [name for name in result.stdout.decode("utf-8", "replace").split("\0") if name]
    except (OSError, subprocess.CalledProcessError):
        pass
    untracked = {"node_modules", "bin", "obj", ".git", "__pycache__"}
    found = []
    for dirpath, dirnames, names in os.walk(root):
        dirnames[:] = [d for d in dirnames if d not in untracked]
        found += [os.path.relpath(os.path.join(dirpath, name), root).replace(os.sep, "/") for name in names]
    return sorted(found)


def check_words(root):
    """No tracked file contains a word of FORBIDDEN_WORDS in its path or its text, in any case, unless it is a name of FORBIDDEN_WORDS_ALLOWED."""
    problems = []
    allowed = re.compile("|".join(re.escape(a) for a in FORBIDDEN_WORDS_ALLOWED), re.IGNORECASE) if FORBIDDEN_WORDS_ALLOWED else None
    words = re.compile("|".join(re.escape(w) for w in FORBIDDEN_WORDS), re.IGNORECASE)

    def hits(text):
        return words.findall(allowed.sub("", text) if allowed else text)

    for rel in tracked_files(root):
        if rel in FORBIDDEN_WORDS_EXEMPT:
            continue
        for word in hits(rel)[:1]:
            problems.append(f"{rel}: the path contains `{word}`; use `{FORBIDDEN_WORDS[word.lower()]}`")
        try:
            with open(os.path.join(root, rel), "rb") as f:
                data = f.read()
        except OSError:
            continue
        text = data.decode("utf-8", "replace")
        if not hits(text):
            continue
        for number, line in enumerate(text.splitlines(), 1):
            for word in hits(line)[:1]:
                problems.append(f"{rel}:{number}: `{word}`; the word is not used in commands, code, docs or plans, use `{FORBIDDEN_WORDS[word.lower()]}` ({line.strip()[:120]})")
    return problems


def check(root):
    return check_retired(root) + check_web_app(root) + check_exist(root) + check_readmes(root) + check_words(root)


def main(argv):
    root = os.path.abspath(argv[1]) if len(argv) > 1 else os.path.abspath(os.path.join(os.path.dirname(__file__), ".."))
    problems = check(root)
    for problem in problems:
        print(problem)
    print(f"{len(problems)} problem(s)" if problems else "no document uses a retired or unknown command name, and no tracked file uses a forbidden word")
    return 1 if problems else 0


if __name__ == "__main__":
    sys.exit(main(sys.argv))
