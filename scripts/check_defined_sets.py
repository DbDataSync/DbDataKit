#!/usr/bin/env python3
"""Sets of values that are defined once and that product code must not spell again.

| Set | Its definition | The screens' mirror |
| --- | --- | --- |
| the Workspace's project kinds | `ProjectKindNames` (DbDataKit.Authoring) | `PROJECT_KIND` in `@dbdatakit/workspace` |
| the definition kinds | `DefinitionKindNames` (DbDataKit.State) | `DEFINITION_KIND` in `@dbdatakit/shell` |
| the identity home's roles the screens use | `OperationRoles` (DbDataKit.Operations) | `HOME_ROLE` in `@dbdatakit/shell` |
| Linux's data root | `SuiteServices.LinuxDataRoot` (DbDataKit.Hosting.Startup) | |
| a delivery subscription's statuses | `SubscriptionStatus` (DbDataKit.State) | `SUBSCRIPTION_STATUS` in the console's `delivery.ts` |
| a release's states | `ReleaseStates` (DbDataKit.State) | `RELEASE_STATE` in the console's `releases.ts` |

The check fails when a mirror's words differ from its definition's, and when product code (C# under a `src` folder, TypeScript under
`Shared/web/<package>/src`; never tests or comments) spells a value of a set where it is used as one.

Most of these words are also ordinary words of other sets (`app`, `report`, `active`, `admin`), so each rule looks for the use, not the word:

- a data root is any string that starts with it;
- a definition kind is a comparison with something named `kind`, a `const` named `...Kind`, a `Kind =>`, a new `DefinitionKind` or a list of
  kinds. Only the hyphenated kinds and `integration` are looked for: `app`, `dashboard`, `report`, `agent` and `skill` are also the words of
  view, app and tool kinds;
- a project kind is the same comparisons in the Authoring libraries, the Workspace server and `@dbdatakit/workspace`, where `kind` means a
  project's kind;
- a status or a state is compared or set in the files of delivery or releases;
- a role is a quoted string in the two web packages that give and ask for home roles (`shell` and `admin`).

Design: docs/code-standards.md
Run from anywhere: python3 -I scripts/check_defined_sets.py [root]
"""
import os
import re
import sys

sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))
import check_engine_names  # noqa: E402
import repo_files  # noqa: E402

STATE = "Shared/src/DbDataKit.State/"
PROJECT_KINDS_CS = "Shared/src/DbDataKit.Authoring/ProjectKindNames.cs"
DEFINITION_KINDS_CS = STATE + "Definitions/DefinitionKindNames.cs"
STATUS_CS = STATE + "Delivery/SubscriptionStatus.cs"
RELEASES_CS = STATE + "Releases/Releases.cs"
ROLES_CS = "Shared/src/DbDataKit.Operations/OperationCaller.cs"
SERVICES_CS = "Shared/src/DbDataKit.Hosting.Startup/SuiteServices.cs"

PROJECT_KINDS_TS = "Shared/web/workspace/src/projectKinds.ts"
DEFINITION_KINDS_TS = "Shared/web/shell/src/definitionKinds.ts"
ROLES_TS = "Shared/web/shell/src/homeRoles.ts"
STATUS_TS = "Shared/web/console/src/delivery.ts"
RELEASES_TS = "Shared/web/console/src/releases.ts"
MIRRORS = (PROJECT_KINDS_TS, DEFINITION_KINDS_TS, ROLES_TS)

# A file where a word of a definition kind names something of another set.
OTHER_SETS = {
    "Shared/src/DbDataKit.Knowledge/GeneratedCatalogKnowledge.cs": "report-catalog is where generated knowledge comes from",
    "Shared/web/console/src/outsideConnections.ts": "report-catalog is a kind of outside connection (ConnectionKinds)",
}


def read(root, path):
    try:
        with open(os.path.join(root, *path.split("/")), encoding="utf-8-sig") as f:
            return f.read()
    except (OSError, UnicodeDecodeError):
        return None


def class_words(text, name):
    """The values of the `const string`s of the static class `name`, in order."""
    start = text.index(f"static class {name}")
    end = text.find("\n}", start)
    return re.findall(r'const string \w+ = "([^"]+)";', text[start:end])


def ts_words(text, name):
    """The values of the object `export const <name> = { ... } as const`."""
    found = re.search(rf"export const {name} = \{{(.*?)\}} as const", text, re.S)
    if not found:
        return None
    body = re.sub(r"/\*.*?\*/|//[^\n]*", "", found.group(1), flags=re.S)
    return re.findall(r":\s*'([^']+)'", body)


def definitions(root):
    words = {
        "project": class_words(read(root, PROJECT_KINDS_CS), "ProjectKindNames"),
        "definition": class_words(read(root, DEFINITION_KINDS_CS), "DefinitionKindNames"),
        "status": class_words(read(root, STATUS_CS), "SubscriptionStatus"),
        "release": class_words(read(root, RELEASES_CS), "ReleaseStates"),
        "role": class_words(read(root, ROLES_CS), "OperationRoles"),
    }
    words["data_root"] = re.search(r'const string LinuxDataRoot = "([^"]+)";', read(root, SERVICES_CS)).group(1)
    return words


def check_mirrors(root, words):
    problems = []
    for path, name, kind in ((PROJECT_KINDS_TS, "PROJECT_KIND", "project"), (DEFINITION_KINDS_TS, "DEFINITION_KIND", "definition"),
                             (ROLES_TS, "HOME_ROLE", "role"), (STATUS_TS, "SUBSCRIPTION_STATUS", "status"), (RELEASES_TS, "RELEASE_STATE", "release")):
        text = read(root, path)
        mirrored = None if text is None else ts_words(text, name)
        if mirrored is None:
            problems.append(f"{path}: {name} is not defined")
        elif kind == "role":  # the screens use only some of the roles
            problems += [f"{path}: {name} spells '{w}', which is not a role of OperationRoles" for w in mirrored if w not in words[kind]]
        elif sorted(mirrored) != sorted(words[kind]):
            problems.append(f"{path}: {name} is {sorted(mirrored)}, but its definition in DbDataKit is {sorted(words[kind])}")
    return problems


def alternatives(values):
    return "|".join(sorted((re.escape(v) for v in values), key=len, reverse=True))


def code_lines(text):
    """(number, line) for the lines that are not wholly a comment, with a trailing comment removed."""
    for number, line in enumerate(text.splitlines(), 1):
        stripped = line.lstrip()
        if stripped.startswith(("//", "*", "/*")):
            continue
        yield number, re.sub(r"""\s//(?![^"'`]*["'`]).*$""", "", line)


class Rules:
    def __init__(self, words):
        # the definition kinds that are no other set's words
        distinct = alternatives([w for w in words["definition"] if "-" in w or w == "integration"])
        project = alternatives(words["project"])
        compare = r"(?:==|!=|===|!==|\bis not\b|\bis\b)"
        self.root = words["data_root"]
        self.csharp_root = re.compile(rf'"{re.escape(self.root)}(?=["/{{])')
        self.csharp_kind = [
            re.compile(rf'\b\w*[Kk]ind\w*\??\)?\s*{compare}\s*\(?\s*"(?:{distinct})"'),
            re.compile(rf'"(?:{distinct})"\s*(?:==|!=)\s*[\w.?]*[Kk]ind\b'),
            re.compile(rf'\bconst string \w*Kind\w* = "(?:{distinct})";'),
            re.compile(rf'\bKind => "(?:{distinct})"'),
            re.compile(r'\bnew DefinitionKind\(\s*"'),
            re.compile(rf'"(?:{distinct})"\s*,\s*"(?:{distinct})"'),
        ]
        self.csharp_project = [
            re.compile(rf'\b\w*[Kk]ind\w*\??\)?\s*{compare}\s*\(?\s*"(?:{project})"'),
            re.compile(rf'\bstring Name => "(?:{project})"'),
            re.compile(rf'"(?:{project})"\s*,\s*"(?:{project})"\s*,\s*"(?:{project})"'),
        ]
        self.web_kind = [
            re.compile(rf"\b\w*[Kk]ind\w*\??\)?\s*(?:===|!==)\s*'(?:{distinct})'"),
            re.compile(rf"\b\w*Kind\s*=\s*'(?:{distinct})'"),
            re.compile(rf"'(?:{distinct})'\s*[,|]\s*'(?:{distinct})'"),
        ]
        self.web_project = [
            re.compile(rf"\b\w*[Kk]ind\w*\??\)?\s*(?:===|!==|\?\?)\s*'(?:{project})'"),
            re.compile(rf"'(?:{project})'\s*[,|]\s*'(?:{project})'"),
        ]
        s = alternatives(words["status"])
        r = alternatives(words["release"])
        self.status = re.compile(rf"""(?:[Ss]tatus\w*\b[^;]*?(?:==|!=|=|,|\()\s*|SetStatus\([^;]*?)(["'])(?:{s})\1""")
        self.release = re.compile(rf"""(?:\b[Ss]tate\w*\s*(?:==|!=|===|!==|:|=)\s*|\b(?:Move|SetItem)\([^;]*?)(["'])(?:{r})\1""")
        self.role = re.compile(r"""(['"`])(?:viewer|admin)\1""")


def has_project_kinds(path):
    return path.startswith(("Shared/src/DbDataKit.Authoring", "DbDataWorkspace/src/", "Shared/web/workspace/src/", STATE + "Workspace/"))


def is_delivery(path):
    return "Delivery" in path or "delivery" in path or "Subscription" in path


def is_release(path):
    return "Release" in path or "release" in path.rsplit("/", 1)[-1]


def is_product_web(path):
    parts = path.split("/")
    return (len(parts) > 4 and parts[0] == "Shared" and parts[1] == "web" and parts[3] == "src"
            and path.endswith((".ts", ".tsx")) and ".test." not in parts[-1] and ".testing." not in parts[-1] and "tests" not in parts)


def check_csharp(path, text, rules):
    problems = []
    for number, line in code_lines(text):
        at = f"{path}:{number}: "
        if path != SERVICES_CS and rules.csharp_root.search(line):
            problems.append(at + f"spells the data root; use SuiteServices.LinuxDataRoot (DbDataKit.Hosting.Startup, {SERVICES_CS})")
        if path != DEFINITION_KINDS_CS and path not in OTHER_SETS and any(rule.search(line) for rule in rules.csharp_kind):
            problems.append(at + f"spells a definition kind; use DefinitionKindNames (DbDataKit.State, {DEFINITION_KINDS_CS})")
        if path != PROJECT_KINDS_CS and has_project_kinds(path) and any(rule.search(line) for rule in rules.csharp_project):
            problems.append(at + f"spells a project kind; use ProjectKindNames (DbDataKit.Authoring, {PROJECT_KINDS_CS})")
        if path != STATUS_CS and is_delivery(path) and rules.status.search(line):
            problems.append(at + f"spells a subscription's status; use SubscriptionStatus (DbDataKit.State, {STATUS_CS})")
        if path != RELEASES_CS and is_release(path) and rules.release.search(line):
            problems.append(at + f"spells a release's state; use ReleaseStates (DbDataKit.State, {RELEASES_CS})")
    return problems


def check_web(path, text, rules):
    problems = []
    package = path.split("/")[2]
    # a mirror's own definition is the one place its words are written
    skipped = []
    for name in ("SUBSCRIPTION_STATUS", "RELEASE_STATE"):
        block = re.search(rf"export const {name} = \{{.*?\}} as const", text, re.S)
        if block:
            skipped.append(range(text.count("\n", 0, block.start()) + 1, text.count("\n", 0, block.end()) + 2))
    for number, line in code_lines(text):
        if path in MIRRORS or any(number in block for block in skipped):
            continue
        at = f"{path}:{number}: "
        if path not in OTHER_SETS and any(rule.search(line) for rule in rules.web_kind):
            problems.append(at + f"spells a definition kind; use DEFINITION_KIND from @dbdatakit/shell ({DEFINITION_KINDS_TS})")
        if has_project_kinds(path) and any(rule.search(line) for rule in rules.web_project):
            problems.append(at + f"spells a project kind; use PROJECT_KIND ({PROJECT_KINDS_TS})")
        if package in ("shell", "admin") and rules.role.search(line):
            problems.append(at + f"spells a role of the identity home; use HOME_ROLE from @dbdatakit/shell ({ROLES_TS})")
        if is_delivery(path) and rules.status.search(line):
            problems.append(at + f"spells a subscription's status; use SUBSCRIPTION_STATUS ({STATUS_TS})")
        if is_release(path) and rules.release.search(line):
            problems.append(at + f"spells a release's state; use RELEASE_STATE ({RELEASES_TS})")
    return problems


def check(root):
    """Returns the list of problems: `path:line: ...`."""
    words = definitions(root)
    rules = Rules(words)
    problems = check_mirrors(root, words)
    for path in sorted(repo_files.list_files(root)):
        csharp = check_engine_names.is_product_code(path)
        if not csharp and not is_product_web(path):
            continue
        text = read(root, path)
        if text is None:
            continue
        problems += (check_csharp if csharp else check_web)(path, text, rules)
    return problems


def main(argv):
    root = os.path.abspath(argv[1]) if len(argv) > 1 else os.path.abspath(os.path.join(os.path.dirname(__file__), ".."))
    problems = check(root)
    for p in problems:
        print(p)
    print(f"{len(problems)} problem(s)" if problems else "the defined sets are spelt only in their definitions")
    return 1 if problems else 0


if __name__ == "__main__":
    sys.exit(main(sys.argv))
