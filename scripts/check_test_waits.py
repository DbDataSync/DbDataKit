#!/usr/bin/env python3
"""Tests wait on what they wait for, not on the clock (docs/ci-lessons.md, "Waits in tests").

A test that sleeps a fixed time and then asserts guesses how long the thing it waits for takes: on a busy runner (Windows above all) the guess is
too short and the test fails now and then, and everywhere else the sleep is time the job spends doing nothing. A test waits on an event instead:
a counter the host exposes (the Runner's scheduler ticks and staging passes, `RunnerHarness.TicksAsync`), a status it reads again until it
changes (bounded by a deadline that only a failure reaches), a fake clock it advances (`FakeTimeProvider`), or a task it awaits.

This reads every tracked C# test source and browser story (a `.cs` or `.spec.ts` file in a folder named `tests` or ending `.Tests`) and
counts the fixed sleeps in it: a `Thread.Sleep(...)` or `Task.Delay(...)` in C#, a `new Promise((resolve) => setTimeout(resolve, ...))` or a
`waitForTimeout(...)` in a story, that is not the body of a loop (a sleep between two reads of a condition is how a bounded wait polls),
is not raced against the awaited task in a `Task.WhenAny` or `Promise.race` (a bound, not a sleep) and is not `Timeout.Infinite`,
`Timeout.InfiniteTimeSpan` or `0`. A story waits on the page instead: an assertion that retries (`expect(...).toHaveText`), or a page opened
again until it shows what the test waits for (`expect(async () => { await page.goto(...); ... }).toPass()`). A sleep that is the point of the
test says why in a comment with the words `on purpose` on its line or one of the three lines above it, and is not counted:

  * a check that something does not happen within a short time (`the waiter is still waiting`), where no event says it never will;
  * fake work that takes time (a task the test cancels, a slow answer the test times out on);
  * a pause that lets another thread reach a point before the test goes on, where the test passes either way.

The sleeps found when the check was added are in `scripts/test_waits_baseline.txt`, one `path: count` per line: a file may hold up to that many.
The baseline only shrinks: a file with more fails the check and lists each of its sleeps, and a file with fewer fails it too, so the line is
lowered or deleted in the commit that replaces them.

Design: docs/ci-lessons.md#waits-in-tests
Run from anywhere: python3 -I scripts/check_test_waits.py [root]
"""
import os
import re
import sys

sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))
from check_env_names import tracked_files  # noqa: E402

BASELINE = "scripts/test_waits_baseline.txt"
SLEEP = re.compile(r"\b(?:Thread\.Sleep|Task\.Delay)\(\s*(?P<arg>[^,)]*)")
# a browser story sleeps with a promise that a timer resolves, or with Playwright's page.waitForTimeout
SPEC_SLEEP = re.compile(r"new Promise(?:<\w*>)?\(\s*\(?\s*(?P<cb>\w+)\s*\)?\s*=>\s*setTimeout\(\s*(?P=cb)\s*,\s*(?P<arg>[^)]*)\)|\bwaitForTimeout\(\s*(?P<arg2>[^)]*)\)")
FOREVER = re.compile(r"^(?:(?:System\.Threading\.)?Timeout\.Infinite(?:TimeSpan)?|0|TimeSpan\.Zero)\s*$")
LOOP = re.compile(r"^\s*(?:while|for|foreach|do)\b|\bwhile\s*\(")
MEMBER = re.compile(r"\b(?:public|private|internal|protected|static|async|function)\s")
MARK = re.compile(r"(?://|/\*|\*).*\bon purpose\b", re.I)
LOOK_BACK = 3
REACH = 40


def is_test_source(path):
    if not path.endswith((".cs", ".spec.ts")):
        return False
    parts = path.split("/")[:-1]
    if any(p in ("bin", "obj", "node_modules") for p in parts):
        return False
    return any(p == "tests" or p.endswith(".Tests") for p in parts)


def indent(line):
    return len(line) - len(line.lstrip())


def in_loop(lines, i):
    """Whether line i is the body of a loop: the loop is on the line itself or is the nearest statement that holds it."""
    if LOOP.search(lines[i]):
        return True
    level = indent(lines[i])
    for j in range(i - 1, max(-1, i - REACH), -1):
        line = lines[j]
        if not line.strip() or indent(line) >= level:
            continue
        if LOOP.search(line):
            return True
        if re.match(r"\s*\{\s*$", line):
            continue
        if MEMBER.search(line):
            return False
        level = indent(line)
    return False


def sleeps_in(text, spec=False):
    """[(line number, line)] of the fixed sleeps of one file; spec: a browser story (TypeScript) rather than C#."""
    lines = text.splitlines()
    found = []
    for i, line in enumerate(lines):
        match = (SPEC_SLEEP if spec else SLEEP).search(line)
        if not match or re.match(r"\s*(?://|\*)", line):
            continue
        arg = match.group("arg") if not spec or match.group("arg") is not None else match.group("arg2")
        if FOREVER.match(arg.strip()) or "WhenAny(" in line or "Promise.race(" in line:
            continue
        if any(MARK.search(l) for l in lines[max(0, i - LOOK_BACK):i + 1]):
            continue
        if in_loop(lines, i):
            continue
        found.append((i + 1, line.strip()))
    return found


def load_baseline(root):
    baseline = {}
    path = os.path.join(root, *BASELINE.split("/"))
    if not os.path.exists(path):
        return baseline
    with open(path, encoding="utf-8") as f:
        for line in f:
            line = line.strip()
            if not line or line.startswith("#"):
                continue
            name, _, count = line.rpartition(":")
            baseline[name.strip()] = int(count)
    return baseline


def check(root, files=None):
    """Returns (problems, tolerated): problems fail the check; tolerated is what the baseline still allows."""
    baseline = load_baseline(root)
    found = {}
    for path in sorted(files if files is not None else tracked_files(root)):
        if not is_test_source(path):
            continue
        try:
            with open(os.path.join(root, *path.split("/")), encoding="utf-8", errors="replace") as f:
                sleeps = sleeps_in(f.read(), spec=path.endswith(".spec.ts"))
        except OSError:
            continue
        if sleeps:
            found[path] = sleeps
    problems, tolerated = [], []
    for path, sleeps in found.items():
        allowed = baseline.get(path, 0)
        if len(sleeps) > allowed:
            problems.append(f"{path}: {len(sleeps)} fixed sleeps, the baseline allows {allowed}. Wait on an event, a status read again until it "
                            "changes, a fake clock or a task; a sleep that is the point of the test says why in a comment with 'on purpose':")
            problems.extend(f"    {path}:{n}: {line[:160]}" for n, line in sleeps)
        elif len(sleeps) < allowed:
            problems.append(f"{path}: {len(sleeps)} fixed sleeps left, the baseline says {allowed}; lower it in {BASELINE}")
        else:
            tolerated.append(f"{path}: {len(sleeps)} (baseline)")
    for path in sorted(set(baseline) - set(found)):
        problems.append(f"{path}: no fixed sleep left, the baseline says {baseline[path]}; delete its line in {BASELINE}")
    return problems, tolerated


def main(argv):
    root = os.path.abspath(argv[1]) if len(argv) > 1 else os.path.abspath(os.path.join(os.path.dirname(__file__), ".."))
    problems, tolerated = check(root)
    for p in problems:
        print(p)
    if problems:
        print(f"{len(problems)} problem(s)")
        return 1
    print(f"check_test_waits: no test sleeps a fixed time outside the baseline ({len(tolerated)} file(s) in it).")
    return 0


if __name__ == "__main__":
    sys.exit(main(sys.argv))
