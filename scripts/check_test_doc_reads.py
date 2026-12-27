#!/usr/bin/env python3
"""A test that reads a documentation file must be declared, so that CI runs it when the file changes.

A change to planning, documentation or Markdown alone starts no product suite (scripts/ci_paths.py, PRODUCT_IGNORE). A test that compares such a
file with the code would then not run on the change that breaks it. Each test project that reads one names it in its `.csproj`:

  <ItemGroup>
    <TestReadsDoc Include="..\\..\\..\\docs\\backup-and-recovery.md" />
  </ItemGroup>

(a path from the project's folder; a wildcard such as `docs\\reference\\*.md` names several). scripts/affected.py runs that project's suite when a
named file changes. This check fails when a test source finds the repository (walks up from the build output, `RepoRoot`, ...) and names a Markdown
file of the repository, or the `docs` folder, that no `TestReadsDoc` item of its project covers, and when an item matches no file.
A change to a Markdown file a project compiles in (`EmbeddedResource`) already runs the unit tests of every project that references it; a test that
reads such a file from the repository instead still declares it. Design: docs/ci-lessons.md#which-changes-start-which-workflow

Run from anywhere: python3 -I scripts/check_test_doc_reads.py [root]
"""
import os
import posixpath
import re
import sys

sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))
import affected  # noqa: E402
import ci_paths  # noqa: E402
import repo_files  # noqa: E402

# A source that finds the repository's files from where it runs.
LOCATES = re.compile(r"\.Parent\b|RepoRoot|RepositoryRoot|RepositoryFile|FindRepo|FindRoot|CallerFilePath|DbDataKit\.slnx|\.slnf\b|\"\.\.\"")
# A C# comment, or a string literal (kept: a `//` inside one is not a comment).
TOKEN = re.compile(r'//[^\n]*|/\*.*?\*/|\$?@?"(?:\\.|[^"\\\n])*"', re.S)
PATH = re.compile(r"^[A-Za-z0-9_.*/{}-]+$")


def literals(text):
    for match in TOKEN.finditer(text):
        token = match.group(0)
        if not token.startswith("/"):
            yield token[token.index('"') + 1:-1].replace("\\\\", "/").replace("\\", "/")


def is_covered(name, patterns, declared, files):
    """Whether a literal of a test source that names documentation is one the project declares; None when it names none. `patterns` are the
    project's TestReadsDoc items, `declared` the repository files they match."""
    while name.startswith(("./", "../")):
        name = name.split("/", 1)[1]
    if not PATH.match(name):
        return None
    if name == "docs":
        return any("docs/" in f for f in declared)
    if not name.endswith(".md"):
        return None
    if "*" in name:
        return any("*" in p and p.endswith(".md") for p in patterns)
    if not any(f == name or f.endswith("/" + name) for f in files):
        return None     # not a file of the repository: a test's own temporary file
    return any(f == name or f.endswith("/" + name) for f in declared)


def check(root):
    graph = affected.Graph(root)
    files = repo_files.list_files(root)
    problems = []
    for project in graph.projects:
        folder = posixpath.dirname(project)
        if "/tests/" not in "/" + project:
            continue
        patterns = graph.doc_reads.get(project, [])
        declared = set()
        for pattern in patterns:
            regex = ci_paths.glob_regex(pattern)
            matched = {f for f in files if regex.match(f)}
            declared |= matched
            if not matched:
                problems.append(f"{project}: TestReadsDoc names {pattern}, which matches no file")
        for rel in files:
            if not (rel.startswith(folder + "/") and rel.endswith(".cs")):
                continue
            with open(os.path.join(root, rel), encoding="utf-8-sig", errors="replace") as f:
                text = f.read()
            code = TOKEN.sub(lambda m: "" if m.group(0).startswith("/") else m.group(0), text)
            if not LOCATES.search(code):
                continue
            for name in sorted(set(literals(text))):
                if is_covered(name, patterns, declared, files) is False:
                    problems.append(f"{rel}: reads the documentation \"{name}\" and {project} has no TestReadsDoc item for it, "
                                    "so CI would not run the test when it changes")
    return problems


def main(argv):
    root = os.path.abspath(argv[1]) if len(argv) > 1 else os.path.abspath(os.path.join(os.path.dirname(__file__), ".."))
    problems = check(root)
    for problem in problems:
        print(problem)
    if problems:
        print(f"{len(problems)} problem(s) (scripts/check_test_doc_reads.py).")
        return 1
    print("check_test_doc_reads: every documentation file a test reads is declared.")
    return 0


if __name__ == "__main__":
    sys.exit(main(sys.argv))
