#!/usr/bin/env python3
"""Run the repository checks: every scripts/check_*.py, found in the folder, never from a list kept here.

  python3 -I scripts/checks.py                    every check_*.py
  python3 -I scripts/checks.py --tests            and the checks' own tests (python3 -I -m unittest discover -s scripts/tests)
  python3 -I scripts/checks.py --premerge         and every premerge_*.py: the checks that hold only for what merges into next or main
                                                  (premerge_no_wip.py fails while a file exists under planning/wip/, which a task branch has)
  python3 -I scripts/checks.py --only <name>      one check, by its file name with or without `check_`, `premerge_` or `.py`
                                                  (a premerge check needs --premerge too)
  python3 -I scripts/checks.py --list             the checks that would run, and nothing else
  python3 -I scripts/checks.py --history-optional pass --history-optional to the checks that read the git history (HISTORY_CHECKS):
                                                  on a shallow clone a fact only the history proves is a warning there, not a failure

Each check runs as `python3 -I <script>` from the root of the repository, several at a time. It prints one line per check, in the order of
their names: PASS or FAIL, the name and the time it took; under a check that failed, or whose output holds a warning, its output.
The exit code is 1 when a check failed, 2 when --only names no check, 0 otherwise.
"""
import concurrent.futures
import os
import re
import subprocess
import sys
import time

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


def command(scripts, name, history_optional):
    if name == TESTS:
        return [sys.executable, "-I", "-m", "unittest", "discover", "-s", os.path.join(scripts, TESTS)]
    args = [sys.executable, "-I", os.path.join(scripts, name + ".py")]
    if history_optional and name in HISTORY_CHECKS:
        args.append("--history-optional")
    return args


def run(scripts, root, name, history_optional):
    start = time.monotonic()
    done = subprocess.run(command(scripts, name, history_optional), cwd=root, stdout=subprocess.PIPE, stderr=subprocess.STDOUT,
                          text=True, encoding="utf-8", errors="replace")
    return name, done.returncode, time.monotonic() - start, done.stdout


def main(argv, scripts=SCRIPTS, root=ROOT, out=sys.stdout):
    args = list(argv)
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
    with concurrent.futures.ThreadPoolExecutor(max_workers=min(8, os.cpu_count() or 2)) as pool:
        # the tests take the longest, so they start first; the lines come out in the order of the names
        order = sorted(names, key=lambda n: n != TESTS)
        futures = {n: pool.submit(run, scripts, root, n, history_optional) for n in order}
        for name in names:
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
