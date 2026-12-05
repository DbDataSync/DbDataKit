#!/usr/bin/env python3
"""Runs one named test many times in a row and reports each run's result: the workflow Test loop (.github/workflows/test-loop.yml).

A fix for a test that fails now and then, often on Windows only, is confirmed by running the test many times on the system where it failed, not
inferred from one green run. This runs the test of a built test project N times (20 by default), each run on its own and with no retry, and
writes a table of the runs (result, tests run, seconds) to the log and to the job's step summary, and the whole output of every run that did not
pass to a file of its own under the output folder, which the workflow uploads.

A run passes when the test command exits 0 and ran at least one test: a name that matches no test is a failed run, never N passes.

The command for each kind of test project:

  * xunit v3 (the project, or a Directory.Build.props above it, references xunit.v3): the built executable,
    `<project>/bin/<config>/<framework>/<Name>[.exe] -method <test>`, or `--filter-method <test>` when the program is a Microsoft.Testing.Platform
    one (`UseMicrosoftTestingPlatformRunner`, as under Shared/tests); either takes a fully qualified name or a pattern with `*`. The program is
    run directly, not through `dotnet test`, so no test host handshake is needed;
  * VSTest (xunit v2: Sync and Build): `dotnet test <project> -c <config> --no-build --filter "FullyQualifiedName~<test>"`.

Usage:
  test_loop.py run --project DIR --test NAME [--runs N] [--configuration Release] [--out DIR] [--summary FILE]

Exits 0 when every run passed, 1 when any run failed, 2 when the project cannot be run (no built output, an unknown kind).

Design: docs/ci-lessons.md#a-test-run-many-times-the-workflow-test-loop
"""
import argparse
import glob
import os
import re
import subprocess
import sys
import time

DEFAULT_RUNS = 20
ANSI = re.compile(r"\x1b\[[0-9;]*[A-Za-z]")
# xunit v3's console runner prints "Total: 1, Errors: 0, Failed: 0, ..."; a Microsoft.Testing.Platform program "total: 1" and "skipped: 0" on lines of
# their own; VSTest "Passed!  - Failed: 0, Passed: 1, Skipped: 0, Total: 1, ..."
TOTAL = re.compile(r"\btotal:\s*(\d+)", re.I)
SKIPPED = re.compile(r"\bskipped:\s*(\d+)", re.I)


def project_texts(project_dir):
    """The project file's text and those of the Directory.Build.props files above it, up to the repository root; None without a project file."""
    files = glob.glob(os.path.join(project_dir, "*.csproj"))
    if not files:
        return None
    texts = []
    with open(files[0], encoding="utf-8") as f:
        texts.append(f.read())
    folder = os.path.abspath(project_dir)
    while True:
        props = os.path.join(folder, "Directory.Build.props")
        if os.path.isfile(props):
            with open(props, encoding="utf-8") as f:
                texts.append(f.read())
        parent = os.path.dirname(folder)
        if parent == folder or os.path.exists(os.path.join(folder, ".git")):
            break
        folder = parent
    return "\n".join(texts)


def project_kind(project_dir):
    """'xunit3-mtp' (xunit v3 whose program is a Microsoft.Testing.Platform one), 'xunit3' (xunit v3, its own console runner) or 'vstest', read
    from the project file and the Directory.Build.props above it; None without a project file."""
    text = project_texts(project_dir)
    if text is None:
        return None
    if not re.search(r"Include=\"xunit\.v3", text):
        return "vstest"
    return "xunit3-mtp" if re.search(r"<UseMicrosoftTestingPlatformRunner>\s*true\s*<", text) else "xunit3"


def built_executable(project_dir, configuration):
    """The built executable of an xunit v3 test project (the newest framework folder), or None."""
    name = os.path.splitext(os.path.basename(glob.glob(os.path.join(project_dir, "*.csproj"))[0]))[0]
    found = []
    for folder in glob.glob(os.path.join(project_dir, "bin", configuration, "net*")):
        for candidate in (os.path.join(folder, name + ".exe"), os.path.join(folder, name)):
            if os.path.isfile(candidate):
                found.append(candidate)
                break
    return sorted(found)[-1] if found else None


def command(project_dir, test, configuration):
    """The command line that runs the test once, or raises ValueError naming what is missing."""
    kind = project_kind(project_dir)
    if kind is None:
        raise ValueError(f"{project_dir} holds no .csproj")
    if kind.startswith("xunit3"):
        exe = built_executable(project_dir, configuration)
        if exe is None:
            raise ValueError(f"{project_dir} has no built executable under bin/{configuration}: build it first (dotnet build -c {configuration})")
        # a Microsoft.Testing.Platform program takes the platform's options; xunit's own console runner takes its own
        return [exe, "--filter-method", test] if kind == "xunit3-mtp" else [exe, "-method", test]
    return ["dotnet", "test", project_dir, "-c", configuration, "--no-build", "--filter", f"FullyQualifiedName~{test}"]


def outcome(exit_code, output):
    """(result word, tests run) of one run: 'passed' only when the command exited 0 and ran a test that was not skipped."""
    text = ANSI.sub("", output)
    totals = [int(t) for t in TOTAL.findall(text)]
    skipped = sum(int(s) for s in SKIPPED.findall(text))
    ran = sum(totals) - skipped if totals else 0
    if exit_code != 0:
        return "failed", ran
    if ran <= 0:
        return "no test ran", ran
    return "passed", ran


def failure_lines(output, limit=12):
    """The lines of a failed run worth reading first: the failure and the assertion, at most `limit`."""
    lines = [l.rstrip() for l in ANSI.sub("", output).splitlines()]
    picked = [l for l in lines if re.search(r"\[FAIL\]|Assert\.|Exception|error|failed", l, re.I)]
    return picked[:limit]


def loop(cmd, runs, out_dir, cwd=None, runner=subprocess.run, clock=time.monotonic, echo=print):
    """Runs `cmd` `runs` times; returns [(run number, result, tests run, seconds, output file or None)]."""
    os.makedirs(out_dir, exist_ok=True)
    rows = []
    for n in range(1, runs + 1):
        started = clock()
        done = runner(cmd, cwd=cwd, stdout=subprocess.PIPE, stderr=subprocess.STDOUT, text=True, errors="replace")
        seconds = clock() - started
        result, ran = outcome(done.returncode, done.stdout or "")
        kept = None
        if result != "passed":
            kept = os.path.join(out_dir, f"run-{n:03d}.log")
            with open(kept, "w", encoding="utf-8") as f:
                f.write(done.stdout or "")
        echo(f"run {n}/{runs}: {result} ({ran} test(s), {seconds:.1f} s)")
        if kept:
            for line in failure_lines(done.stdout or ""):
                echo(f"    {line}")
        rows.append((n, result, ran, seconds, kept))
    return rows


def summary(test, project, rows):
    """The Markdown table of the runs, with a first line that counts them."""
    passed = sum(1 for r in rows if r[1] == "passed")
    lines = [f"### {test}", "", f"{project}: **{passed} of {len(rows)} runs passed**.", "", "| Run | Result | Tests | Seconds | Output |", "| --- | --- | --- | --- | --- |"]
    for n, result, ran, seconds, kept in rows:
        lines.append(f"| {n} | {result} | {ran} | {seconds:.1f} | {os.path.basename(kept) if kept else ''} |")
    return "\n".join(lines) + "\n"


def main(argv=None):
    parser = argparse.ArgumentParser(description=__doc__.split("\n")[0])
    sub = parser.add_subparsers(dest="verb", required=True)
    run = sub.add_parser("run")
    run.add_argument("--project", required=True, help="the test project's folder")
    run.add_argument("--test", required=True, help="the test: a fully qualified name, or a pattern with * (xunit v3)")
    run.add_argument("--runs", type=int, default=DEFAULT_RUNS)
    run.add_argument("--configuration", default="Release")
    run.add_argument("--out", default="test-loop")
    run.add_argument("--summary", default=os.environ.get("GITHUB_STEP_SUMMARY"))
    args = parser.parse_args(argv)
    if args.runs < 1:
        print("--runs must be 1 or more", file=sys.stderr)
        return 2
    try:
        cmd = command(args.project, args.test, args.configuration)
    except ValueError as ex:
        print(f"test_loop: {ex}", file=sys.stderr)
        return 2
    print("command: " + " ".join(cmd))
    rows = loop(cmd, args.runs, args.out)
    text = summary(args.test, args.project, rows)
    print(text)
    if args.summary:
        with open(args.summary, "a", encoding="utf-8") as f:
            f.write(text)
    return 0 if all(r[1] == "passed" for r in rows) else 1


if __name__ == "__main__":
    sys.exit(main())
