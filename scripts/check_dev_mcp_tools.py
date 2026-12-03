#!/usr/bin/env python3
"""The development MCP forwarder's list of tools (`scripts/dev-mcp-tools.json`) is current with the products' goldens of MCP tools.

The forwarder (`scripts/dev-mcp.py`) answers `tools/list` from that committed list, made from a running development instance with
`python3 -I scripts/dev-mcp.py --write-tools`, which records the SHA-256 of each golden it was made with. This check fails, naming the golden, when a
golden changed since (an operation added, renamed or removed in a product), and when a tool the list sends to the console names an operation that is
not a line of its service's golden. To fix it: `scripts/dev-instance.sh start` on the changed code, then `python3 -I scripts/dev-mcp.py --write-tools`,
and commit the list.

Run from anywhere: python3 -I scripts/check_dev_mcp_tools.py [root]
"""
import hashlib
import json
import sys
from pathlib import Path

# The same table as scripts/dev-mcp.py's GOLDENS: per service, its golden of MCP tools.
GOLDENS = {
    "console": "DbDataKit/tests/DbDataKit.Server.Tests/golden/mcp-tools.txt",
    "gateway": "DbDataGateway/tests/DbDataGateway.Tests/Hosting/Golden/mcp-tools.txt",
    "runner": "DbDataRunner/tests/DbDataRunner.Tests/golden/mcp-tools.txt",
    "workspace": "DbDataWorkspace/tests/DbDataWorkspace.Tests/golden/mcp-tools.txt",
}
LIST = "scripts/dev-mcp-tools.json"
FIX = "start the development instance on this code (scripts/dev-instance.sh start), then run python3 -I scripts/dev-mcp.py --write-tools and commit " + LIST


def problems(root: Path) -> list[str]:
    found = []
    try:
        listing = json.loads((root / LIST).read_text(encoding="utf-8"))
    except (OSError, ValueError) as error:
        return [f"{LIST} does not read: {error}"]
    recorded = listing.get("goldens") or {}
    names = {}
    for service, path in GOLDENS.items():
        file = root / path
        if not file.exists():
            found.append(f"{path}, the golden of MCP tools of the {service}, is missing")
            continue
        names[service] = {line.split()[0] for line in file.read_text(encoding="utf-8").splitlines() if line.strip()}
        if recorded.get(path) != hashlib.sha256(file.read_bytes()).hexdigest():
            found.append(f"{path} changed since {LIST} was made: {FIX}")
    for entry in listing.get("tools") or []:
        if entry.get("route") != "console":
            continue
        service = entry.get("service") or "console"
        operation = entry.get("operation") or entry.get("remote") or ""
        if service in names and operation not in names[service]:
            found.append(f"{LIST} offers '{entry['tool']['name']}', but '{operation}' is not a line of {GOLDENS[service]}: {FIX}")
    return found


def main(argv: list[str]) -> int:
    root = Path(argv[0]).resolve() if argv else Path(__file__).resolve().parent.parent
    found = problems(root)
    for line in found:
        print(f"check_dev_mcp_tools: {line}", file=sys.stderr)
    if found:
        return 1
    print("the development MCP forwarder's tools agree with the goldens of MCP tools")
    return 0


if __name__ == "__main__":
    sys.exit(main(sys.argv[1:]))
