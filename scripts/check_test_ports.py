#!/usr/bin/env python3
"""No test finds a port by binding port 0 and letting it go (docs/ci-lessons.md, "Ports of test hosts").

A port found that way is free only at that moment, and it is in the range the system takes the local ports of outgoing connections from, so
another connection can hold it before the host binds it (on Windows above all, where the ports are handed out one after the other). A test host
binds port 0 itself and the test reads the port back; a host whose ports must be known before it starts takes them from
`DbDataKit.Testing.TestPorts.Free()` and starts through `TestPorts.StartAsync` or `TestPorts.StartHttpListener`, which try new ports when one
was taken; a port nothing answers on is `TestPorts.Unanswered`.

This fails, naming the file and the line, for a bind of port 0 in a test source (a `.cs` or `.ts` file in a folder named `tests` or ending
`.Tests`, or under `e2e`) unless a comment on that line or on one of the three lines above it says the listener is `held` or `kept`: a listener
that the test keeps bound for as long as it uses the port (a fake service, a port held on purpose to see a host refuse it) is fine, and the
comment says so. The binds it looks for:

  * C#: `new TcpListener(IPAddress.<any>, 0)`, `TcpListener.Create(0)`, `.Bind(new IPEndPoint(IPAddress.<any>, 0))`;
  * TypeScript: `.listen(0`.

The helper itself (`Shared/src/DbDataKit.Testing.Ports`) is not a test source.

Run from anywhere: python3 -I scripts/check_test_ports.py [root]
Design: docs/ci-lessons.md#ports-of-test-hosts
"""
import os
import re
import sys

sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))
from check_env_names import tracked_files  # noqa: E402

CS_BINDS = re.compile(r"new\s+(?:System\.Net\.Sockets\.)?TcpListener\(\s*(?:System\.Net\.)?IPAddress\.\w+\s*,\s*0\s*\)|TcpListener\.Create\(\s*0\s*\)"
                      r"|\.Bind\(\s*new\s+(?:System\.Net\.)?IPEndPoint\(\s*(?:System\.Net\.)?IPAddress\.\w+\s*,\s*0\s*\)\s*\)")
TS_BINDS = re.compile(r"\.listen\(\s*0\b")
MARK = re.compile(r"(?://|/\*|\*).*\b(?:held|kept)\b", re.I)
LOOK_BACK = 3


def is_test_source(path):
    if not path.endswith((".cs", ".ts")):
        return False
    parts = path.split("/")[:-1]
    if any(p in ("bin", "obj", "node_modules") for p in parts):
        return False
    return any(p == "tests" or p == "e2e" or p.endswith(".Tests") for p in parts)


def problems_in(path, text):
    pattern = CS_BINDS if path.endswith(".cs") else TS_BINDS
    lines = text.splitlines()
    found = []
    for i, line in enumerate(lines):
        if not pattern.search(line):
            continue
        window = lines[max(0, i - LOOK_BACK):i + 1]
        if any(MARK.search(l) for l in window):
            continue
        found.append(f"{path}:{i + 1}: binds port 0; a test does not find a port by binding port 0 and letting it go. Let the host bind port 0 itself, "
                     "or take the port from TestPorts.Free() and start through TestPorts.StartAsync or StartHttpListener (TestPorts.Unanswered for a "
                     "port nothing answers on); a listener the test keeps bound says so in a comment with 'held' or 'kept'")
    return found


def check(root):
    problems = []
    for path in sorted(tracked_files(root)):
        if not is_test_source(path):
            continue
        try:
            with open(os.path.join(root, *path.split("/")), encoding="utf-8", errors="replace") as f:
                text = f.read()
        except OSError:
            continue
        problems.extend(problems_in(path, text))
    return problems


def main(argv):
    root = os.path.abspath(argv[1]) if len(argv) > 1 else os.path.abspath(os.path.join(os.path.dirname(__file__), ".."))
    problems = check(root)
    for p in problems:
        print(p)
    print(f"{len(problems)} problem(s)" if problems else "no test finds a port by binding port 0 and letting it go")
    return 1 if problems else 0


if __name__ == "__main__":
    sys.exit(main(sys.argv))
