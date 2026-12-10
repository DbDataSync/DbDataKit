#!/usr/bin/env python3
"""One part of a solution's test projects, as a solution filter, so one suite can run as several CI jobs.

A part is named by a regular expression over the names (the `.csproj` file name without its extension) of the projects under a `tests` folder.
With `--matching` the filter holds those whose names match; with `--rest` it holds every other project of the input, so the two parts together
hold every project, and a new test project always lands in one of them. Each part builds the projects its test projects reference, listed or
not.

The input is a solution (`.slnx`) or a solution filter (`.slnf`, such as the one `scripts/affected.py --write-slnf` writes for a pull request); a
filter's output names the filter's own solution.

  python3 -I scripts/solution_part.py Shared/DbDataKit.Shared.slnx Shared/part.slnf --matching '^DbDataKit\\.(State|Scheduling|Runner)(\\.|$)'
  python3 -I scripts/solution_part.py Shared/affected.slnf Shared/part.slnf --rest '^DbDataKit\\.(State|Scheduling|Runner)(\\.|$)'

It prints `<out>: <n> project(s), <t> test project(s)`. A test project is one that `dotnet test` runs: a project under a `tests` folder, which
`Shared/tests/Directory.Build.props` gives the test framework (`xunit.v3`), unless its `.csproj` removes that reference or sets `IsTestProject`
to false (a program a test starts, such as `DbDataKit.Sandbox.WslcProbe` or `DbDataKit.Runner.TestPackage`). A part with no test project is
built but not tested: `dotnet test` fails with "No test projects were found" on a filter that holds none.

Standard library only. Design: docs/ci-lessons.md#timing-two-core-runners
"""
import argparse
import json
import os
import posixpath
import re
import sys


def _norm(path):
    return posixpath.normpath(path.replace("\\", "/"))


def read_projects(root, source):
    """The solution `source` belongs to (relative to root) and the projects it lists, relative to that solution's folder."""
    with open(os.path.join(root, source), encoding="utf-8-sig") as f:
        text = f.read()
    if source.endswith(".slnf"):
        data = json.loads(text)["solution"]
        solution = _norm(posixpath.join(posixpath.dirname(_norm(source)), _norm(data["path"])))
        return solution, [_norm(p) for p in data["projects"]]
    return _norm(source), [_norm(p) for p in re.findall(r"<Project\s+Path=\"([^\"]+\.csproj)\"", text)]


def in_tests(project):
    """A project under a `tests` folder: the projects a part is chosen from."""
    return "tests" in project.split("/")[:-1]


_NOT_A_TEST = re.compile(r"<PackageReference\s+Remove=\"xunit\.v3\"|<IsTestProject>\s*false\s*</IsTestProject>", re.IGNORECASE)


def is_test(project, folder=None):
    """A project `dotnet test` runs: under a `tests` folder, and its `.csproj` (read from `folder`, the solution's folder) keeps the test
    framework the folder gives it. Without `folder`, or when the file cannot be read, the folder alone decides."""
    if not in_tests(project):
        return False
    if folder is None:
        return True
    try:
        with open(os.path.join(folder, project), encoding="utf-8-sig") as f:
            text = f.read()
    except OSError:
        return True
    return _NOT_A_TEST.search(text) is None


def name_of(project):
    return posixpath.splitext(posixpath.basename(project))[0]


def part(projects, pattern, rest):
    """The projects of one part: the projects under a `tests` folder whose names match `pattern`, or (rest) every other project."""
    expr = re.compile(pattern)
    picked = lambda p: in_tests(p) and expr.search(name_of(p)) is not None  # noqa: E731
    return [p for p in projects if picked(p) != rest]


def write(root, source, out, pattern, rest):
    solution, projects = read_projects(root, source)
    chosen = part(projects, pattern, rest)
    rel_solution = posixpath.relpath(solution, posixpath.dirname(_norm(out)) or ".")
    with open(os.path.join(root, out), "w", encoding="utf-8") as f:
        json.dump({"solution": {"path": rel_solution, "projects": chosen}}, f, indent=2)
        f.write("\n")
    return chosen


def main(argv=None):
    parser = argparse.ArgumentParser(description=__doc__.splitlines()[0])
    parser.add_argument("source", help="the solution (.slnx) or solution filter (.slnf) to take the part from")
    parser.add_argument("out", help="the solution filter to write")
    group = parser.add_mutually_exclusive_group(required=True)
    group.add_argument("--matching", metavar="REGEX", help="the projects under a tests folder whose names match REGEX")
    group.add_argument("--rest", metavar="REGEX", help="every project but those under a tests folder whose names match REGEX")
    parser.add_argument("--root", default=".", help="the folder the paths are relative to (default: the current folder)")
    args = parser.parse_args(argv)
    rest = args.rest is not None
    chosen = write(args.root, args.source, args.out, args.rest if rest else args.matching, rest)
    solution, _ = read_projects(args.root, args.source)
    folder = os.path.join(args.root, posixpath.dirname(solution))
    print(f"{args.out}: {len(chosen)} project(s), {sum(1 for p in chosen if is_test(p, folder))} test project(s)")
    return 0


if __name__ == "__main__":
    sys.exit(main())
