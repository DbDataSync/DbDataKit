#!/usr/bin/env python3
r"""The four services' programs are `dbdatakit-console`, `dbdatakit-gateway`, `dbdatakit-runner` and `dbdatakit-workspace`; `dbdatakit` is the host
service's. Their releases carry the same names: the release tags, the zips and MSIs, the images and the install folders. This check fails, naming the
file and the line, for any tracked text file that still uses an old program name:

  * an old program's file: `dbdatagateway.exe`, `dbdatakit.dll`, `dbdatarunner.deps.json` and the like;
  * an old program typed with one of its commands: `dbdatagateway server run`, `dbdatakit instance add`, `dbdataworkspace --version` (the nouns
    are read from each product's sources by scripts/check_docs_commands.py, with the ones every program has);
  * an old program in a `dist.json` (`"exe": "dbdatarunner"`), an `<AssemblyName>` or a command line's `Program` constant;
  * an old program as a quoted name in code that treats it as a program, in any file (a test's `.spec.ts` as much as a `.cs`):
    `expect(program).toBe('dbdatarunner')`, `program: 'dbdatagateway'`, `BinaryPath = Path.Combine(dir, "dbdataworkspace")`,
    `spawn('dbdatarunner', args)`, `FileName = "dbdatagateway.exe"`;
  * an old image name in a `docker build`, `run`, `create`, `pull`, `push` or `tag` command: `docker build -t dbdatagateway .`;
  * an old release name: a release tag (`dbdatagateway/v2026.12.1.100`, `"$product/v"` is not a hit), a zip or MSI
    (`dbdatarunner-v<version>-win-x64.zip`, `dbdatagateway-export-v...`), a dry run's artifact (`release-dbdataworkspace`), an image
    (`ghcr.io/<owner>/dbdatagateway`, `ghcr.io/<owner>/dbdatakit`), the `product` of a `dist.json` or of `dist/suite.json`. The console's old
    release name `dbdatakit` names the host service's release now: its tag `dbdatakit/v<version>`, its zip and its artifact are not hits;
  * an old install folder: `/opt/dbdatagateway`, `/opt/dbdatakit/dbdatakit-console` (the console's), `/etc/dbdatarunner`,
    `/var/lib/dbdataworkspace`, `%ProgramFiles%\DbDataGateway`, `C:\Program Files\DbDataKit\dbdatakit-console`.

The four services' product ids are their programs' names too: what a server reports on `/version`, joins and announces itself with, the console's keys
for its servers, the ids the state keeps, the default folders under `%LOCALAPPDATA%`, the compose files' instance names and the test environment's
profile (`testenv.sh env dbdatakit-gateway`). So the check also fails for:

  * an old server id as a word of its own, anywhere: `"dbdatagateway"`, `product === 'dbdatarunner'`, `DBDATAKIT_INSTANCE_NAME: dbdataworkspace`,
    `testenv.sh env dbdatagateway` (a word joined to more, such as `dbdatagateway_state` or `dbdatagateway-ci.yml`, is not a hit);
  * the console's old id `dbdatakit` as a quoted product: `"product":"dbdatakit"`, `Product = "dbdatakit"`, `product: 'dbdatakit'`.

The old names stay where they name something that is not a program, a release or a product id: the Windows service names (`DbDataGateway`), the
suite's folders (`/var/lib/dbdatakit/<service>`, `%ProgramData%\DbDataKit`, `/opt/dbdatakit/export` in the Gateway's export image) and the
test environment's profile of the suite's own suites (`testenv.sh env dbdatakit`). An earlier release's lower-case Windows service name
(`dbdatagateway`), which Windows takes for `DbDataGateway`, is marked where a doc or a test names it.

The host service's own folder, `DbDataHost/`, is not searched for the console's old name `dbdatakit`: there it is the host service's program
(`<AssemblyName>dbdatakit</AssemblyName>`, `dbdatakit.dll`, `dbdatakit serve`). Its other old names are searched as everywhere.

Exempt:
  * for good (`EXEMPT_FILES`, `EXEMPT_PREFIXES`): the history (planning/, the release notes, CHANGELOG.md, docs/ci-lessons.md and
    docs/ci-flakes.md, which quote the failures of their day), the scripts of earlier renames and their tests, this check and its test;
  * a line with the marker `retired-name-ok` on itself or the line above (a test that shows the old name is refused, a release note, a name kept
    on purpose such as the earlier tags a check reads);
  * the files in `scripts/program_names_baseline.txt`, one `path: count` per line, up to that many hits: files that change only with the
    owner's approval. The baseline only shrinks: a count higher than the file's hits, or a line for a file with none, fails, so lower or delete it.

Binary files are skipped. Tracked files come from `git ls-files`; a folder that is not a repository is walked.
Design: docs/install.md#program-names
Run from anywhere: python3 -I scripts/check_program_names.py [root]
"""
import os
import re
import subprocess
import sys

sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))
import check_docs_commands  # noqa: E402  (the nouns of each program, read from its sources)

# old program -> (new program, the product folder whose sources hold its commands)
RENAMED = {
    "dbdatakit": ("dbdatakit-console", "DbDataKit"),
    "dbdatagateway": ("dbdatakit-gateway", "DbDataGateway"),
    "dbdatarunner": ("dbdatakit-runner", "DbDataRunner"),
    "dbdataworkspace": ("dbdatakit-workspace", "DbDataWorkspace"),
}
# What every program of the suite answers, whatever its sources say.
COMMON_WORDS = ["server", "service", "state", "health", "secret", "cert", "config", "help", "--help", "--version"]
BASELINE = "scripts/program_names_baseline.txt"
OK_MARK = "retired-name-ok"
EXEMPT_FILES = {
    "docs/release-notes-pending.md": "release notes: the old and the new name, on purpose",
    "docs/ci-lessons.md": "CI lessons quote the commands and messages of the day they were learnt",
    "docs/ci-flakes.md": "the flakes quote the jobs and messages of their day",
    "scripts/check_program_names.py": "this script holds the patterns",
    "scripts/tests/test_check_program_names.py": "the test of this script",
    "scripts/branches-to-delete.txt": "the names of branches pushed before the rename",
}
EXEMPT_PREFIXES = ("planning/", "docs/release-notes/", "scripts/rename_", "scripts/tests/test_rename_")
EXEMPT_NAMES = {"CHANGELOG.md"}
# the host service's program is `dbdatakit`, the console's old name: its own folder names it as a program
HOST_FOLDER = "DbDataHost/"
# `dbdatakit setup invite host`, a machine's token: the host passes it to the console, whose old program had `setup invite` for one server only
HOST_INVITE = re.compile(r"(?<![\w@.$-])dbdatakit[ \t]+setup[ \t]+invite[ \t]+host(?![\w-])")

FILE = r"\.(?:exe|dll|pdb|deps\.json|runtimeconfig\.json)\b"
BEFORE = r"(?<![\w@.$-])"
# a release tag or a zip may follow a slash (`releases/download/dbdatagateway/v...`, `assets/dbdatarunner-v...`)
RELEASE_BEFORE = r"(?<![\w@.$-])"
# what follows `<old>/v` in a tag, and `<old>-v` in a zip: a version, a placeholder or a variable, or the end of the name
VERSION_NEXT = r"(?:[0-9<$\{*]|(?=[\"'`\s)\]]|$))"
# the four servers' old ids as a folder (the console's `dbdatakit` is also the suite's folder name, so it has a pattern of its own)
SERVERS = ("dbdatagateway", "dbdatarunner", "dbdataworkspace")
WINDOWS_NAMES = ("DbDataGateway", "DbDataRunner", "DbDataWorkspace")
PROGRAM_FILES = r"(?i:%ProgramFiles%|\$env:ProgramFiles|ProgramFiles|Program Files|Programs)\)?['\"\s,]*[\\/]*['\"]?"


def tracked_files(root):
    """Relative paths ('/'), from git when `root` is a repository, else by walking it."""
    if os.path.exists(os.path.join(root, ".git")):
        try:
            out = subprocess.run(["git", "-C", root, "ls-files", "-z"], capture_output=True, check=True).stdout.decode("utf-8", "replace")
            return [p for p in out.split("\0") if p]
        except (OSError, subprocess.CalledProcessError):
            pass
    files = []
    for folder, dirs, names in os.walk(root):
        dirs[:] = [d for d in dirs if d not in (".git", "node_modules", "bin", "obj")]
        for name in names:
            files.append(os.path.relpath(os.path.join(folder, name), root).replace(os.sep, "/"))
    return files


def words_of(root, old):
    """The words that make `<old> <word>` a command: the program's nouns from its sources, and the common ones."""
    new, folder = RENAMED[old]
    words = set(COMMON_WORDS)
    if os.path.isdir(os.path.join(root, folder, "src")):
        saved = dict(check_docs_commands.PRODUCTS)
        try:
            check_docs_commands.PRODUCTS[new] = folder
            words |= {c[0] for c in check_docs_commands.commands_of(root, new)}
        finally:
            check_docs_commands.PRODUCTS.clear()
            check_docs_commands.PRODUCTS.update(saved)
    # the host service's program `dbdatakit` has commands of its own named `service` (`dbdatakit service unit`) and `state`
    # (`dbdatakit state grants`, `dbdatakit state password`) and `release` (`dbdatakit release check`) and `config`
    # (`dbdatakit config show`, the host's report of the machine)
    if old == "dbdatakit":
        words.discard("service")
        words.discard("state")
        words.discard("release")
        words.discard("config")
        # `dbdatakit host list` and `dbdatakit host forget`: the console's noun `host` came with the host service, which passes it to the
        # console, so the console's old program never had it
        words.discard("host")
    return words


def patterns(root):
    """[(compiled pattern, old program, the file names it applies to or None for every file)] of every way an old program or an old release
    name is used."""
    found = []
    for old in RENAMED:
        name = re.escape(old)
        words = "|".join(re.escape(w) for w in sorted(words_of(root, old), key=len, reverse=True))
        found.append((re.compile(BEFORE + name + FILE), old, None))
        found.append((re.compile(BEFORE + name + r"(?:\.exe)?[ \t]+(?:" + words + r")(?![\w-])"), old, None))
        found.append((re.compile(r'"exe"\s*:\s*"' + name + r'(?:\.exe)?"'), old, None))
        found.append((re.compile(r"<AssemblyName>" + name + r"</AssemblyName>"), old, None))
        found.append((re.compile(r'\bconst\s+string\s+Program\s*=\s*"' + name + '"'), old, None))
        # a name in code quotes (' or ") the line treats as a program, in any language: `expect(program).toBe('<old>')`, `program: '<old>'`, `BinaryPath =
        # Path.Combine(dir, "<old>")`, `spawn('<old>', args)`, `FileName = "<old>.exe"`; a product id is a `product`, a service or a channel, never these
        quoted = r"['\"]" + name + r"(?:\.exe)?['\"]"
        found.append((re.compile(r"(?i:\bprogram|\bexe\b|(?<!\.)\bexecutable|\bbinary)[^'\"\n]{0,40}" + quoted), old, None))
        found.append((re.compile(r"\b(?:spawn\w*|exec\w*|Process\.Start|ProcessStartInfo|FileName\s*=)\s*\(?\s*" + quoted), old, None))
        # an image built, run or pushed under the old name: `docker build -t <old> .`, `docker run -p 7821:7821 <old>`
        found.append((re.compile(r"\bdocker\s+(?:build|run|create|pull|push|tag)\b[^\n#]*\s" + name + r"(?::[\w.-]+)?(?=[\s\"'`]|$)"), old, None))
        # the release names: the tag, the zips and MSIs, a dry run's artifact, the image, the product of a dist.json or dist/suite.json. The
        # console's old release name `dbdatakit` is the host service's release now (its tag, zip and artifact), so only its image is a hit.
        if old != "dbdatakit":
            found.append((re.compile(RELEASE_BEFORE + name + r"/v" + VERSION_NEXT), old, None))
            found.append((re.compile(RELEASE_BEFORE + name + r"(?:-export)?-v" + VERSION_NEXT), old, None))
            found.append((re.compile(r"\brelease-" + name + r"(?![\w-])"), old, None))
            found.append((re.compile(r'"product"\s*:\s*"' + name + '"'), old, ("dist.json", "suite.json")))
        found.append((re.compile(r"\bghcr\.io/[^/\s]+/" + name + r"(?![\w-])"), old, None))
    # the product ids: an old server id as a word of its own, or at the end of a name built from it (a test id such as
    # `upgrades-versions-<old>`), and the console's old id as a quoted product; the bare `dbdatakit` after a dash is the suite's name in
    # other names (`svc-dbdatakit`), so only its quoted product is a hit
    for old in SERVERS:
        found.append((re.compile(r"(?<![\w@.$/\\])" + old + r"(?![\w-])"), old, None))
    found.append((re.compile(r"""(?i:\bproduct\b)["']?\s*(?:[:=]|===|==)\s*["']dbdatakit["']"""), "dbdatakit", None))
    # the install folders
    for old in SERVERS:
        found.append((re.compile(r"/(?:opt|etc|var/lib|var/log)/" + old + r"(?![\w-])"), old, None))
    # `/opt/dbdatakit` is the host service's install folder now (install.sh --system); the console's program in it is still a hit
    found.append((re.compile(r"/opt/dbdatakit/dbdatakit-console\b"), "dbdatakit", None))
    for old, windows in zip(SERVERS, WINDOWS_NAMES):
        found.append((re.compile(PROGRAM_FILES + r"(?i:" + windows + r")(?![\w-])"), old, None))
    found.append((re.compile(PROGRAM_FILES + r"(?i:DbDataKit)[\\/]+dbdatakit-console\b"), "dbdatakit", None))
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


def exempt(rel):
    return rel in EXEMPT_FILES or rel == BASELINE or rel.startswith(EXEMPT_PREFIXES) or os.path.basename(rel) in EXEMPT_NAMES


def hits(root):
    """{path: [(line number, old program, shortened line)]} for every tracked text file that is not exempt."""
    compiled = patterns(root)
    found = {}
    for rel in tracked_files(root):
        if exempt(rel):
            continue
        try:
            with open(os.path.join(root, rel), "rb") as f:
                data = f.read()
        except OSError:
            continue
        if b"\0" in data or b"dbdata" not in data.lower():
            continue
        lines = data.decode("utf-8", "replace").splitlines()
        for number, line in enumerate(lines, 1):
            if OK_MARK in line or (number > 1 and OK_MARK in lines[number - 2]):
                continue
            line = HOST_INVITE.sub("", line)
            for pattern, old, names in compiled:
                if names and os.path.basename(rel) not in names:
                    continue
                if old == "dbdatakit" and rel.startswith(HOST_FOLDER):
                    continue
                if pattern.search(line):
                    found.setdefault(rel, []).append((number, old, line.strip()[:160]))
                    break
    return found


def check(root):
    """Returns (problems, warnings): problems fail the check; warnings are what the baseline still tolerates."""
    baseline = load_baseline(root)
    found = hits(root)
    problems, warnings = [], []
    for rel, lines in sorted(found.items()):
        allowed = baseline.get(rel, 0)
        if allowed == 0:
            for number, old, text in lines:
                problems.append(f"{rel}:{number}: the program `{old}` is now `{RENAMED[old][0]}`, and so are its release tags, packages, install folders and product id: {text}")
        elif len(lines) > allowed:
            problems.append(f"{rel}: {len(lines)} lines name an old program, the baseline allows {allowed}")
        elif len(lines) < allowed:
            problems.append(f"{rel}: {len(lines)} lines name an old program, the baseline says {allowed}; lower it in {BASELINE}")
        else:
            warnings.append(f"{rel}: {len(lines)} (baseline)")
    for rel in sorted(set(baseline) - set(found)):
        problems.append(f"{rel}: in {BASELINE} but names no old program any more (or is not tracked); delete the line")
    return problems, warnings


def main(argv):
    root = os.path.abspath(argv[1]) if len(argv) > 1 else os.path.abspath(os.path.join(os.path.dirname(__file__), ".."))
    problems, warnings = check(root)
    for w in warnings:
        print(f"warning (baseline): {w}")
    for p in problems:
        print(p)
    print(f"{len(problems)} problem(s)" if problems else "every program of the suite is named dbdatakit-<service>")
    return 1 if problems else 0


if __name__ == "__main__":
    sys.exit(main(sys.argv))
