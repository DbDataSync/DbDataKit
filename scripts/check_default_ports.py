#!/usr/bin/env python3
"""The suite's listening ports: one range, a sub-block per service, no shared default and no Windows default port.

The host service can run every server on one machine, so each listener of each service needs a default of its own, and the defaults stay
out of the ports Windows uses itself. The design is docs/install.md, "Ports". This reads
  * the suite range and the sub-blocks from the startup library's table of services (`SuiteServices.cs`, declarations
    `public static PortRange <Name>Ports { get; } = new(<first>, <last>);`, `Suite` being the whole range), and
  * the default of each listener from the source that declares it (a file and a regular expression whose group 1 is the port),
and fails when
  * a declaration is not found (the entry here is out of date: a renamed constant or a moved default must be fixed here too),
  * a sub-block lies outside the suite range, or two sub-blocks overlap,
  * a listener's default lies outside its service's sub-block (and so outside the suite range),
  * two listeners share a port, or
  * the suite range, a sub-block or a default holds one of Windows' default ports (WINDOWS_PORTS).
The Gateway's listeners (public, Flight SQL, management) have no default of their own: each takes a free port of the block `Gateway` at its first start (GATEWAY_LISTENERS), so the check
fails when a fixed default for one comes back in its options, and when the block is not declared. A listener with no sub-block at all is checked for the last two only.
The Gateway's modules answer on its public listener under /-/ (docs/serving-layer.md, "The public listener"), so no doc names the fixed ports its listeners had in
earlier releases (OLD_GATEWAY_PORTS, 8815 to 8822) as a port to use: the check fails on a Markdown file that names one. It reads every Markdown file except
  * the history (DOC_HISTORY: the release notes, the CI lessons, flakes and failures, and planning/), and
  * the files in a folder of _SKIP_DIRS, at any depth: git's folder, build output and packages, `.claude/` (agent and skill instructions, and the agents'
    worktrees), and the local folders of the development instance and the downloaded engines (`.dev`, `.duckdb`, `.polyglot`).
Run from anywhere: python3 -I scripts/check_default_ports.py [root]
"""
import os
import re
import sys

TABLE = "Shared/src/DbDataKit.Hosting.Startup/SuiteServices.cs"
_BLOCK = re.compile(r"public\s+static\s+PortRange\s+(\w+)Ports\s*\{\s*get;\s*\}\s*=\s*new\(\s*(\d+)\s*,\s*(\d+)\s*\)\s*;")

# Ports Windows listens on or hands out itself: HTTP, HTTPS, RPC, SMB, Remote Desktop, CDP, WSD, WinRM (HTTP, HTTPS), Delivery Optimization,
# the WinRM compatibility listener, and the dynamic range.
WINDOWS_PORTS = [(80, 80), (443, 443), (135, 135), (445, 445), (3389, 3389), (5040, 5040), (5357, 5357), (5985, 5985), (5986, 5986),
                 (7680, 7680), (47001, 47001), (49152, 65535)]

# (service and listener, file, pattern with the port as group 1, the Nth match that counts, the sub-block in SuiteServices.cs or None)
LISTENERS = [
    ("DbDataKit (the console)", "DbDataKit/src/DbDataKit.Server/ConsoleSettings.cs", r'DefaultListen = "https://[^":]+:(\d+)"', 1, "Console"),
    ("DbDataWorkspace", "DbDataWorkspace/src/DbDataWorkspace.Server/WorkspaceSettings.cs", r'DefaultListen = "https://[^":]+:(\d+)"', 1, "Workspace"),
    ("DbDataRunner", "DbDataRunner/src/DbDataRunner.Server/RunnerSettings.cs", r'DefaultListen = "https://[^":]+:(\d+)"', 1, "Runner"),
]

# The Gateway's listeners take their port from the block `Gateway`: (listener, file, pattern of a fixed default that must not be there, block)
GATEWAY_LISTENERS = [
    ("DbDataGateway public listener", "DbDataGateway/src/DbDataGateway.Server/Configuration/GatewayOptions.cs", r"public int Port \{ get; set; \} = (\d+);", "Gateway"),
    ("DbDataGateway Flight SQL", "DbDataGateway/src/DbDataGateway.Server/Configuration/GatewayOptions.cs", r"public List<string> Listen \{ get; set; \} = \[(?!\])", "Gateway"),
    ("DbDataGateway management", "DbDataGateway/src/DbDataGateway.Server/Configuration/GatewayOptions.cs", r"public int Port \{ get; set; \} = (\d+);", "Gateway"),
]


# The fixed ports the Gateway's listeners had before they took free ports of its block and before the modules moved under /-/ on the public listener.
OLD_GATEWAY_PORTS = range(8815, 8823)
_OLD_PORT = re.compile(r"(?<![\d.,])(" + "|".join(str(p) for p in OLD_GATEWAY_PORTS) + r")(?![\d])")

# Markdown that records what was, and keeps old ports as history: release notes, CI lessons, flakes and failures, and the plans.
DOC_HISTORY = ("docs/release-notes", "docs/ci-lessons.md", "docs/ci-flakes.md", "docs/ci-failures.md", "planning/")
_SKIP_DIRS = {".git", "node_modules", "bin", "obj", ".claude", ".dev", ".duckdb", ".polyglot"}


def check_docs(root, problems):
    """Every Markdown file outside the history: no line names a port of OLD_GATEWAY_PORTS."""
    for folder, dirs, files in os.walk(root):
        dirs[:] = sorted(d for d in dirs if d not in _SKIP_DIRS)
        for name in sorted(files):
            if not name.endswith(".md"):
                continue
            rel = os.path.relpath(os.path.join(folder, name), root).replace(os.sep, "/")
            if rel.startswith(DOC_HISTORY):
                continue
            with open(os.path.join(folder, name), encoding="utf-8", errors="replace") as f:
                for number, line in enumerate(f, 1):
                    for port in _OLD_PORT.findall(line):
                        problems.append(f"{rel}:{number}: names {port}, a fixed port the Gateway's listeners no longer have; name the public listener and the module's /-/ path "
                                        "(docs/serving-layer.md, \"The public listener\"), or a port of the Gateway's block 7820 to 7839")


def read(root, rel):
    with open(os.path.join(root, rel), encoding="utf-8") as f:
        return f.read()


def describe(first, last):
    return str(first) if first == last else f"{first} to {last}"


def windows_ports_in(first, last):
    """Windows' default ports between first and last, as text."""
    return [describe(max(a, first), min(b, last)) for a, b in WINDOWS_PORTS if a <= last and b >= first]


def read_blocks(root, table, problems):
    """The sub-blocks of the table, {name: (first, last)}; problems found in it are added to problems."""
    try:
        text = read(root, table)
    except OSError:
        problems.append(f"{table} does not exist; fix TABLE in scripts/check_default_ports.py")
        return {}
    blocks = {}
    for name, first, last in _BLOCK.findall(text):
        first, last = int(first), int(last)
        if first > last:
            problems.append(f"{table}: {name}Ports starts at {first} after it ends at {last}")
        blocks[name] = (first, last)
    if "Suite" not in blocks:
        problems.append(f"{table}: no SuitePorts declaration (public static PortRange SuitePorts {{ get; }} = new(<first>, <last>);)")
        return blocks
    suite = blocks["Suite"]
    for hit in windows_ports_in(*suite):
        problems.append(f"the suite range {describe(*suite)} holds Windows' default port {hit}")
    subs = [(name, b) for name, b in blocks.items() if name != "Suite"]
    for name, (first, last) in subs:
        if first < suite[0] or last > suite[1]:
            problems.append(f"the sub-block {name} ({describe(first, last)}) lies outside the suite range {describe(*suite)}")
    for i, (a_name, (a_first, a_last)) in enumerate(subs):
        for b_name, (b_first, b_last) in subs[i + 1:]:
            if a_first <= b_last and b_first <= a_last:
                problems.append(f"the sub-blocks {a_name} ({describe(a_first, a_last)}) and {b_name} ({describe(b_first, b_last)}) overlap")
    return blocks


def check_gateway(root, blocks, listeners, table, problems):
    """The Gateway's listeners: no fixed default in the options, and the block they choose from is declared."""
    for name, rel, pattern, block in listeners:
        if block not in blocks:
            problems.append(f"{name}: the sub-block {block} is not declared in {table}; fix the entry in scripts/check_default_ports.py")
        try:
            text = read(root, rel)
        except OSError:
            problems.append(f"{name}: {rel} does not exist; fix the entry in scripts/check_default_ports.py")
            continue
        if re.search(pattern, text):
            problems.append(f"{name}: {rel} gives a listener a fixed default again (pattern {pattern}); a Gateway listener takes a free port of the block {block} at its first start")


def check(root, listeners=LISTENERS, table=TABLE, gateway=None, docs=True):
    problems = []
    blocks = read_blocks(root, table, problems)
    if docs:
        check_docs(root, problems)
    check_gateway(root, blocks, GATEWAY_LISTENERS if gateway is None else gateway, table, problems)
    seen = {}
    for name, rel, pattern, nth, block in listeners:
        try:
            text = read(root, rel)
        except OSError:
            problems.append(f"{name}: {rel} does not exist; fix the entry in scripts/check_default_ports.py")
            continue
        found = re.findall(pattern, text)
        if len(found) < nth:
            problems.append(f"{name}: no default port found in {rel} (pattern {pattern}); fix the entry in scripts/check_default_ports.py")
            continue
        port = int(found[nth - 1])
        if port in seen:
            problems.append(f"port {port} is the default of both '{seen[port]}' and '{name}'")
        else:
            seen[port] = name
        for hit in windows_ports_in(port, port):
            problems.append(f"'{name}' defaults to {hit}, one of Windows' default ports")
        if block is None:
            continue
        if block not in blocks:
            problems.append(f"{name}: the sub-block {block} is not declared in {table}; fix the entry in scripts/check_default_ports.py")
            continue
        first, last = blocks[block]
        if not first <= port <= last:
            problems.append(f"'{name}' defaults to {port}, outside its sub-block {block} ({describe(first, last)})")
    return problems, seen


def main(argv):
    root = argv[1] if len(argv) > 1 else os.path.dirname(os.path.dirname(os.path.abspath(__file__)))
    problems, seen = check(root)
    for p in problems:
        print(p)
    if problems:
        return 1
    print(f"{len(seen)} default ports, none shared, each in its sub-block of the suite range; the Gateway's listeners take free ports of its block; no doc names an old Gateway port")
    return 0


if __name__ == "__main__":
    sys.exit(main(sys.argv))
