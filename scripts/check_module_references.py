#!/usr/bin/env python3
"""A serving module reaches data only through the serving core, checked before any build.

The modules that serve people (views, delivery, apps, agents, knowledge, identity, the Workspace's server library) read rows through
IServingQueries and IServingEntities, so the core is the one place the access rules are applied. A module that references a connection provider
or the semantic engine's executors, itself or through another library, holds a way to a source around those rules. The C# conformance test
`ModuleReferenceRulesTests` (Shared/tests/DbDataKit.Serving.Abstractions.Tests) checks the same rule after a build; this check runs it in seconds
on the project files and sources alone, so a pull request that adds such a reference fails in the repository checks whatever suites it selects.

The lists are read from the C# files, so the two checks cannot disagree:
  * the forbidden projects, the projects a module may not reference itself and the forbidden types from POLICY
    (`DefaultForbiddenProjects`, `DefaultForbiddenDirectProjects`, `DefaultForbiddenTokens`), and
  * the modules, the core, the clients (projects that call a Gateway and serve no one) and the serving libraries from TESTS (`Modules`, `Core`,
    `Clients`, `servingLibraries`).
A list that is not found there fails the check, naming the file: rename it here too.

For each module project it fails when
  * a forbidden project is in the closure of its `ProjectReference` and `<DbDataKitReference Include="X" />` items (the latter is
    Shared/src/DbDataKit.X/DbDataKit.X.csproj, as the products' Directory.Build.targets map it), with the shortest chain of references,
  * it references a project of `DefaultForbiddenDirectProjects` itself (the registry that finds the providers), or
  * a source file under its folder (not bin or obj) uses a forbidden type as a word outside comments and string literals;
and it fails when a module project is missing, or when a project under Shared/src references a serving library and is neither a module, the core
nor a client.
The message of a reference is the C# rule's: `<module>: project: references <lib> (<chain>), which opens a data source; read through IServingQueries
or IServingEntities instead`.
Run from anywhere: python3 -I scripts/check_module_references.py [root]
"""
import os
import re
import sys
import xml.etree.ElementTree as ET
from collections import deque

SHARED_SOURCE = "Shared/src"
POLICY = "Shared/src/DbDataKit.Serving.Conformance/ModuleReferenceRules.cs"
TESTS = "Shared/tests/DbDataKit.Serving.Abstractions.Tests/ModuleReferenceRulesTests.cs"

PROJECT_MESSAGE = "which opens a data source; read through IServingQueries or IServingEntities instead"
SOURCE_MESSAGE = "which runs a statement against a data source or scans one; ask IServingQueries or IServingEntities"

# Comments, verbatim, raw, interpolated and plain strings, and character literals: the C# rule's `Literals` pattern.
_LITERALS = re.compile(r'//[^\n]*|/\*.*?\*/|@"(?:[^"]|"")*"|\$?"""[\s\S]*?"""|\$?"(?:\\.|[^"\\\n])*"|\'(?:\\.|[^\'\\\n])\'', re.S)
_STRING = re.compile(r'"([^"\\]*)"')


class ListNotFound(Exception):
    pass


class Policy:
    def __init__(self, forbidden, forbidden_direct, tokens, modules=(), core=(), serving_libraries=(), clients=()):
        self.forbidden = set(forbidden)
        self.forbidden_direct = set(forbidden_direct)
        self.tokens = list(tokens)
        self.modules = list(modules)
        self.core = list(core)
        self.clients = list(clients)
        self.serving_libraries = list(serving_libraries)


def _read(root, rel):
    with open(os.path.join(root, rel), encoding="utf-8") as f:
        return f.read()


def _strings(text, rel, pattern, name):
    """The string literals of the initializer that `pattern` finds (group 1), or ListNotFound naming the file and the list."""
    m = re.search(pattern, text, re.S)
    if not m:
        raise ListNotFound(f"{rel}: the list {name} was not found; the check reads its lists from this file, so rename it in scripts/check_module_references.py too")
    values = _STRING.findall(m.group(1))
    if not values:
        raise ListNotFound(f"{rel}: the list {name} holds no names")
    return values


def load_policy(root):
    """The lists of the C# rule and its test, read from their files."""
    policy = _read(root, POLICY)
    forbidden = _strings(policy, POLICY, r"DefaultForbiddenProjects\s*=\s*new\s+HashSet<string>\([^)]*\)\s*\{(.*?)\}\s*;", "DefaultForbiddenProjects")
    m = re.search(r"DefaultForbiddenDirectProjects\s*=\s*new\s+HashSet<string>\(([^)]*)\)\s*\{(.*?)\}\s*;", policy, re.S)
    if not m:
        raise ListNotFound(f"{POLICY}: the list DefaultForbiddenDirectProjects was not found; the check reads its lists from this file, so rename it in scripts/check_module_references.py too")
    direct = set(_STRING.findall(m.group(2)))
    if "DefaultForbiddenProjects" in m.group(1):
        direct |= set(forbidden)
    tokens = _strings(policy, POLICY, r"DefaultForbiddenTokens\s*=\s*\[(.*?)\]\s*;", "DefaultForbiddenTokens")
    tests = _read(root, TESTS)
    modules = _strings(tests, TESTS, r"\bModules\s*=\s*\[(.*?)\]\s*;", "Modules")
    core = _strings(tests, TESTS, r"\bCore\s*=\s*\[(.*?)\]\s*;", "Core")
    clients = _strings(tests, TESTS, r"\bClients\s*=\s*\[(.*?)\]\s*;", "Clients")
    serving = _strings(tests, TESTS, r"\bservingLibraries\s*=\s*new\s*\[\]\s*\{(.*?)\}\s*;", "servingLibraries")
    return Policy(forbidden, direct, tokens, modules, core, serving, clients)


def _name(path):
    return os.path.splitext(os.path.basename(path))[0]


def references(shared_source, project_file):
    """The project files a project references, by `ProjectReference` and `DbDataKitReference`, in the order they are written."""
    if not os.path.isfile(project_file):
        return []
    directory = os.path.dirname(project_file)
    found = []
    for element in ET.parse(project_file).getroot().iter():
        include = element.get("Include")
        if include is None:
            continue
        tag = element.tag.rsplit("}", 1)[-1]
        if tag == "ProjectReference":
            found.append(os.path.normpath(os.path.join(directory, include.replace("\\", "/"))))
        elif tag == "DbDataKitReference":
            found.append(os.path.join(shared_source, "DbDataKit." + include, "DbDataKit." + include + ".csproj"))
    return found


def closure(shared_source, project_file):
    """Each project a project reaches, directly or through others, with the shortest chain of names from the project to it."""
    start = _name(project_file)
    seen = {start}
    queue = deque([(project_file, [start])])
    while queue:
        file, chain = queue.popleft()
        for reference in references(shared_source, file):
            name = _name(reference)
            if name in seen:
                continue
            seen.add(name)
            path = chain + [name]
            yield name, path
            if os.path.isfile(reference):
                queue.append((reference, path))


def code(text):
    """The source without comments, string and character literals, so a word in a sentence or a message is not taken for a use of a type."""
    return _LITERALS.sub(" ", text)


def check_sources(module, directory, policy):
    tokens = re.compile(r"\b(" + "|".join(re.escape(t) for t in policy.tokens) + r")\b")
    files = []
    for dirpath, dirnames, filenames in os.walk(directory):
        dirnames[:] = [d for d in dirnames if d not in ("bin", "obj")]
        files.extend(os.path.join(dirpath, f) for f in filenames if f.endswith(".cs"))
    findings = []
    for file in sorted(files, key=lambda f: os.path.relpath(f, directory).replace(os.sep, "/")):
        relative = os.path.relpath(file, directory).replace(os.sep, "/")
        with open(file, encoding="utf-8-sig", errors="replace") as f:
            found = sorted(set(m.group(0) for m in tokens.finditer(code(f.read()))))
        if found:
            findings.append(f"{module}: source: {relative} uses {', '.join(found)}, {SOURCE_MESSAGE}")
    return findings


def check_project(shared_source, project_file, policy):
    """The findings for one module project: forbidden projects in its closure, then forbidden types in its own sources."""
    name = _name(project_file)
    findings = []
    for project, chain in closure(shared_source, project_file):
        if project != name and (project in policy.forbidden or (len(chain) == 2 and project in policy.forbidden_direct)):
            findings.append(f"{name}: project: references {project} ({' -> '.join(chain)}), {PROJECT_MESSAGE}")
    findings.extend(check_sources(name, os.path.dirname(project_file), policy))
    return findings


def project_path(shared_source, module):
    return os.path.join(shared_source, "DbDataKit." + module, "DbDataKit." + module + ".csproj")


def unclassified(shared_source, policy):
    """The projects under the shared sources that reference a serving library and are neither a checked module, the core nor a client."""
    known = {"DbDataKit." + n for n in policy.modules + policy.core + policy.clients}
    found = []
    for dirpath, dirnames, filenames in os.walk(shared_source):
        dirnames[:] = sorted(d for d in dirnames if d not in ("bin", "obj", "tests", "node_modules"))
        for f in sorted(filenames):
            if not f.endswith(".csproj") or _name(f) in known:
                continue
            with open(os.path.join(dirpath, f), encoding="utf-8-sig") as handle:
                text = handle.read()
            if any(("DbDataKit." + lib + ".csproj") in text or ('Include="' + lib + '"') in text for lib in policy.serving_libraries):
                found.append(_name(f))
    return found


def check(root):
    """Every problem in the repository at root, as lines."""
    try:
        policy = load_policy(root)
    except (ListNotFound, OSError) as e:
        return [str(e)]
    shared_source = os.path.join(root, SHARED_SOURCE)
    problems = []
    for module in policy.modules:
        path = project_path(shared_source, module)
        if not os.path.isfile(path):
            problems.append(f"{module}: the module project {os.path.relpath(path, root)} does not exist; rename it in Modules of {TESTS} too")
            continue
        problems.extend(check_project(shared_source, path, policy))
    others = unclassified(shared_source, policy)
    if others:
        problems.append(f"{', '.join(others)} reference a serving library and are neither checked as a module nor named as the core or a client; "
                        f"add each to Modules (it serves people), Core or Clients (it calls a Gateway and serves no one) in {TESTS}")
    return problems


def main(argv):
    root = argv[1] if len(argv) > 1 else os.path.dirname(os.path.dirname(os.path.abspath(__file__)))
    problems = check(root)
    for p in problems:
        print(p)
    if problems:
        print(f"check_module_references: {len(problems)} problem(s); a serving module reaches rows through IServingQueries or IServingEntities only "
              "(docs/ci-lessons.md, \"Access rules\")", file=sys.stderr)
        return 1
    print("check_module_references: every serving module reaches data only through the serving core")
    return 0


if __name__ == "__main__":
    sys.exit(main(sys.argv))
