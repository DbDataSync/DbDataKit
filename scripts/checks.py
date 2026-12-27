#!/usr/bin/env python3
"""Run the repository checks: every scripts/check_*.py, found in the folder, never from a list kept here.

  python3 -I scripts/checks.py                    every check_*.py
  python3 -I scripts/checks.py --tests            and the checks' own tests (the tests of python3 -I -m unittest discover -s scripts/tests,
                                                  split into one part per processor and at least two, each part a process of its own)
  python3 -I scripts/checks.py --premerge         and every premerge_*.py: the checks that hold only for what merges into dev
                                                  (premerge_no_wip.py fails while a file exists under planning/wip/, which a task branch has)
  python3 -I scripts/checks.py --only <name>      one check, by its file name with or without `check_`, `premerge_` or `.py`
                                                  (a premerge check needs --premerge too)
  python3 -I scripts/checks.py --list             the checks that would run, and nothing else
  python3 -I scripts/checks.py --history-optional pass --history-optional to the checks that read the git history (HISTORY_CHECKS):
                                                  on a shallow clone a fact only the history proves is a warning there, not a failure

Each check runs as `python3 -I <script>` from the root of the repository, several at a time. It prints one line per check, in the order of
their names: PASS or FAIL, the name and the time it took; under a check that failed, or whose output holds a warning, its output.
The tests are one line too (`tests`), though they run as several parts side by side: most of their time is spent waiting for the processes
they start (a fake server's start, a git command), which one process running them in turn adds up. Each part takes every n-th test in the order
of their ids, so the tests of one slow class are spread over the parts. Design: docs/ci-lessons.md#workflow-files
The exit code is 1 when a check failed, 2 when --only names no check, 0 otherwise.
"""
import concurrent.futures
import os
import re
import subprocess
import sys
import time
import unittest

SCRIPTS = os.path.dirname(os.path.abspath(__file__))
ROOT = os.path.dirname(SCRIPTS)
HISTORY_CHECKS = {"check_plans"}
TESTS = "tests"
_WARNING = re.compile(r"warn", re.I)


def discover(scripts=SCRIPTS, premerge=False):
    """The names of the checks in the folder, sorted: check_*.py, and premerge_*.py when asked."""
    prefixes = ("check_", "premerge_") if premerge else ("check_",)
    return sorted(f[:-3] for f in os.listdir(scripts) if f.endswith(".py") and f.startswith(prefixes))


def select(names, only):
    """The one name of `names` that `only` means, or None."""
    wanted = only[:-3] if only.endswith(".py") else only
    for name in names:
        if wanted in (name, name.removeprefix("check_"), name.removeprefix("premerge_")):
            return name
    return None


def test_parts():
    """How many parts the tests are split into: one per processor, at least two."""
    return max(2, os.cpu_count() or 2)


def command(scripts, name, history_optional, part=None):
    if name == TESTS:
        index, count = part or (0, 1)
        return [sys.executable, "-I", os.path.abspath(__file__), "--test-part", os.path.join(scripts, TESTS), str(index), str(count)]
    args = [sys.executable, "-I", os.path.join(scripts, name + ".py")]
    if history_optional and name in HISTORY_CHECKS:
        args.append("--history-optional")
    return args


def flatten(suite):
    for test in suite:
        if isinstance(test, unittest.TestSuite):
            yield from flatten(test)
        else:
            yield test


def run_test_part(folder, index, count, stream=sys.stderr):
    """Runs every `count`-th test of `folder`, from the `index`-th, in the order of their ids; the exit code (0 when they all passed).
    The tests are found as `python3 -m unittest discover -s <folder>` finds them; a module that fails to import is a failing test of one part."""
    tests = sorted(flatten(unittest.defaultTestLoader.discover(folder)), key=lambda t: t.id())
    suite = unittest.TestSuite(tests[index::count])
    result = unittest.TextTestRunner(stream=stream, warnings="default").run(suite)
    return 0 if result.wasSuccessful() else 1


def run(scripts, root, name, history_optional, part=None):
    start = time.monotonic()
    done = subprocess.run(command(scripts, name, history_optional, part), cwd=root, stdout=subprocess.PIPE, stderr=subprocess.STDOUT,
                          text=True, encoding="utf-8", errors="replace")
    return name, done.returncode, time.monotonic() - start, done.stdout


def combined(results):
    """One result of the test parts: failed when one failed, the time of the slowest, the output of each."""
    code = max(r[1] for r in results)
    output = "".join(f"part {i + 1} of {len(results)}:\n{r[3]}" for i, r in enumerate(results))
    return TESTS, code, max(r[2] for r in results), output


def main(argv, scripts=SCRIPTS, root=ROOT, out=sys.stdout):
    args = list(argv)
    if args[:1] == ["--test-part"]:
        return run_test_part(args[1], int(args[2]), int(args[3]))
    flags = {"--list", "--tests", "--premerge", "--history-optional"}
    only = None
    if "--only" in args:
        i = args.index("--only")
        if i + 1 >= len(args):
            print("checks: --only needs the name of a check", file=out)
            return 2
        only = args[i + 1]
        del args[i:i + 2]
    unknown = [a for a in args if a not in flags]
    if unknown:
        print(f"checks: unknown argument {' '.join(unknown)}; see the top of scripts/checks.py", file=out)
        return 2

    names = discover(scripts, premerge="--premerge" in args)
    if only is not None:
        name = select(names, only)
        if name is None:
            print(f"checks: no check named {only}; the checks are: {', '.join(names)}"
                  + ("" if "--premerge" in args else " (a premerge_ check needs --premerge)"), file=out)
            return 2
        names = [name]
    if "--tests" in args:
        names = names + [TESTS]
    if "--list" in args:
        for name in names:
            print(name, file=out)
        return 0

    history_optional = "--history-optional" in args
    started = time.monotonic()
    failed = []
    parts = test_parts() if TESTS in names else 0
    # the test parts mostly wait on the processes they start, so they get workers of their own beside the checks'
    with concurrent.futures.ThreadPoolExecutor(max_workers=min(8, os.cpu_count() or 2) + parts) as pool:
        # the tests take the longest, so they start first; the lines come out in the order of the names
        test_futures = [pool.submit(run, scripts, root, TESTS, history_optional, (i, parts)) for i in range(parts)]
        futures = {n: pool.submit(run, scripts, root, n, history_optional) for n in names if n != TESTS}
        for name in names:
            if name == TESTS:
                _, code, seconds, output = combined([f.result() for f in test_futures])
            else:
                _, code, seconds, output = futures[name].result()
            print(f"{'PASS' if code == 0 else 'FAIL'}  {name:<32} {seconds:6.2f}s", file=out, flush=True)
            if code != 0:
                failed.append(name)
            if code != 0 or _WARNING.search(output):
                for line in output.rstrip().splitlines():
                    print(f"      {line}", file=out)
    print(f"checks: {len(names) - len(failed)} passed, {len(failed)} failed in {time.monotonic() - started:.1f}s"
          + (f": {', '.join(failed)}" if failed else ""), file=out)
    return 1 if failed else 0


if __name__ == "__main__":
    sys.exit(main(sys.argv[1:]))
