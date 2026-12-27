#!/usr/bin/env python3
"""The development Gateway MCP proxy: a stdio MCP server, for a Claude Code session on this checkout, that forwards each tool call to the Gateway's
`mcp` module of the development instance `scripts/dev-instance.sh` runs, signed in as an end user. A session sees through it what an end user's agent
sees on the Gateway, and a change it asks for waits in the Gateway's own inbox. Development only: it ships in no release.

It is a configuration of its own (the server `dbdatakit-dev-gateway` of `.mcp.json`), apart from the development MCP forwarder `scripts/dev-mcp.py`
(`dbdatakit-dev`), which is the console's configuration as its administrator. Nothing of the console is listed here, and nothing here goes to the
console.

The tools it lists are the committed list `scripts/dev-gateway-mcp-tools.json`, under the module's own names (`semantic_model_list`,
`approval_status`), so a session sees them from its start, before the instance runs. A call goes to `/-/mcp` on the Gateway's public listener, the
address the Gateway pinned in `.dev/gateway/config/server.yaml`, which must be a loopback address, over TLS that trusts only the instance's own
certificates (the console's, and the Gateway's self-signed one that its public listener serves), with the end user's token
`.dev/gateway-end-user-token`. When the instance does not answer, the call returns the tool error "the development instance is not running; run `scripts/dev-instance.sh start`". The proxy never starts the instance.

The end user is the Gateway's service account `development-end-user`, with the roles viewer and author on the Gateway and no other: it reads and
drafts as an end user does, and cannot answer an approval. Its token is not the development administrator's (`.dev/token`).

Other modes, for `scripts/dev-instance.sh` and for keeping the list current:

  python3 -I scripts/dev-gateway-mcp.py --end-user-token <program ...>
      makes `.dev/gateway-end-user-token` when it is missing or refused (start runs it); <program ...> runs the Gateway's command line, such as
      `dotnet DbDataGateway/src/DbDataGateway.Server/bin/Debug/net10.0/dbdatakit-gateway.dll`
  python3 -I scripts/dev-gateway-mcp.py --write-tools
      writes `scripts/dev-gateway-mcp-tools.json` from the running module, with the checksum of the Gateway's golden of MCP tools it was made with
      (scripts/check_dev_mcp_tools.py fails when the golden changed since)
"""
import hashlib
import importlib.util
import json
import os
import re
import subprocess
import sys
from pathlib import Path

ROOT = Path(__file__).resolve().parent.parent

# The forwarder's helpers: the addresses under .dev/, the instance's certificates, the pinned HTTPS request and the stdio loop.
_spec = importlib.util.spec_from_file_location("dev_mcp", Path(__file__).resolve().with_name("dev-mcp.py"))
dev_mcp = importlib.util.module_from_spec(_spec)
_spec.loader.exec_module(dev_mcp)

TOOLS_FILE = ROOT / "scripts" / "dev-gateway-mcp-tools.json"
GOLDEN = dev_mcp.GOLDENS["gateway"]
MCP_PATH = "/-/mcp"  # the module's path on the Gateway's public listener
GATEWAY_CERTIFICATE = "dbdatagateway-selfsigned.cer"  # the certificate the Gateway serves there, under .dev/gateway

# The end user: a service account of the Gateway's identity home, its roles there, and the file its token is kept in under .dev/.
ACCOUNT = "development-end-user"
ROLES = "viewer,author"
TOKEN_FILE = "gateway-end-user-token"
TOKEN_NAME = "development Gateway MCP proxy"


def fingerprints(root: Path) -> set[str]:
    """The SHA-256 of each certificate the proxy trusts: the console's, and the one the Gateway serves on its public listener, its self-signed
    `.dev/gateway/dbdatagateway-selfsigned.cer` (DER, written beside its `.pfx`)."""
    known = dev_mcp.fingerprints(root)
    cer = dev_mcp.dev(root) / "gateway" / GATEWAY_CERTIFICATE
    if cer.exists():
        known.add(hashlib.sha256(cer.read_bytes()).hexdigest())
    return known


def endpoint(root: Path) -> tuple[str, str | None]:
    """The module's MCP endpoint and the end user's token."""
    return dev_mcp.address(root, "gateway") + MCP_PATH, dev_mcp.token(root, TOKEN_FILE)


class Proxy(dev_mcp.Forwarder):
    """Answers the MCP messages of one stdio session, sending each call to the Gateway's mcp module as the end user."""

    NAME = "dbdatakit-dev-gateway"
    WHAT = "proxy"
    INSTRUCTIONS = ("The tools of the Gateway's mcp module of the development instance this checkout runs (scripts/dev-instance.sh), as an end user "
                    "(the service account development-end-user, roles viewer and author): what an end user's agent sees. Reads run at once. A tool "
                    "that changes something waits for a person in the Gateway's own inbox (the console's Approvals page, in the preview, as the "
                    "development administrator); ask approval_status with the id you are given. If the instance is not running, run "
                    "scripts/dev-instance.sh start.")

    def __init__(self, root: Path = ROOT, tools_file: Path = TOOLS_FILE):
        super().__init__(root, tools_file)

    def known(self) -> set[str]:
        return fingerprints(self.root)

    def target(self, entry: dict) -> tuple[str, str | None, str, str]:
        if entry.get("route") != "gateway-mcp":
            raise dev_mcp.Refused(f"the proxy calls only the Gateway's mcp module, not the {entry.get('route')}")
        url, bearer = endpoint(self.root)
        return url, bearer, entry["remote"], "Gateway's mcp module"


# ---- start's token for the end user ----

def instance_id(root: Path) -> str:
    """The Gateway's instance id, which its roles are given on: the `instanceId` line of its settings file."""
    text = dev_mcp.read(dev_mcp.dev(root) / "gateway" / "config" / "server.yaml") or ""
    m = re.search(r"^instanceId:\s*['\"]?([^'\"\s#]+)", text, re.MULTILINE)
    if not m:
        raise dev_mcp.NotRunning("the gateway has no instanceId in .dev/gateway/config/server.yaml")
    return m.group(1)


def identity(program: list[str], root: Path, *args: str) -> dict:
    """Runs `identity <verb> ...` of the Gateway's command line on its data folder and gives its JSON document's data."""
    command = [*program, "identity", *args, "--repo", str(dev_mcp.dev(root) / "gateway"), "--format", "json"]
    try:
        done = subprocess.run(command, capture_output=True, text=True, timeout=180)
    except FileNotFoundError as error:
        raise dev_mcp.Refused(f"the Gateway's command line does not run ({program[0]} is not on the PATH)") from error
    try:
        document = json.loads(done.stdout)
    except ValueError:
        document = None
    if done.returncode != 0 or not isinstance(document, dict) or not document.get("ok"):
        errors = "; ".join(document.get("errors") or []) if isinstance(document, dict) else (done.stderr or done.stdout).strip()
        raise dev_mcp.Refused(f"`identity {args[0]}` of the Gateway failed ({done.returncode}): {errors}")
    return document.get("data") or {}


def end_user_token(program: list[str], root: Path = ROOT) -> int:
    """Makes `.dev/gateway-end-user-token` when it is missing or the module refuses it: the service account `development-end-user` when the home has
    none, the roles viewer and author on this Gateway (given again each time, so a role taken away comes back), and a token of the account (365 days).
    The Gateway's command line works on its state directly, so the Gateway need not be in development mode for it."""
    url, current = endpoint(root)
    known = fingerprints(root)
    if current:
        status, _ = dev_mcp.post(url, {"jsonrpc": "2.0", "id": 1, "method": "tools/list"}, current, known)
        if status == 200:
            return 0
    accounts = identity(program, root, "service-account-list").get("accounts") or []
    account = next((a for a in accounts if isinstance(a, dict) and a.get("name") == ACCOUNT), None)
    if account is None:
        account = identity(program, root, "service-account-add", "--name", ACCOUNT,
                           "--description", "The end user of the development Gateway MCP proxy (scripts/dev-gateway-mcp.py)")
    identity(program, root, "assign", "--user", account["id"], "--server", instance_id(root), "--roles", ROLES)
    made = identity(program, root, "token-create", "--account", ACCOUNT, "--name", TOKEN_NAME, "--days", "365")
    if not made.get("token"):
        raise dev_mcp.Refused(f"`identity token-create` of the Gateway gave no token for '{ACCOUNT}'")
    path = dev_mcp.dev(root) / TOKEN_FILE
    old = os.umask(0o077)
    try:
        path.unlink(missing_ok=True)
        path.write_text(made["token"] + "\n", encoding="utf-8")
    finally:
        os.umask(old)
    return 0


# ---- the committed list ----

def write_tools(root: Path = ROOT, out: Path = TOOLS_FILE) -> int:
    """The list of tools, made from the running module as the end user sees it."""
    url, bearer = endpoint(root)
    status, answer = dev_mcp.post(url, {"jsonrpc": "2.0", "id": 1, "method": "tools/list"}, bearer, fingerprints(root))
    if status != 200 or not isinstance(answer, dict) or "result" not in answer:
        raise dev_mcp.Refused(f"the Gateway's mcp module answered tools/list with {status}: {answer}")
    entries = [{"route": "gateway-mcp", "remote": tool["name"], "tool": tool} for tool in answer["result"]["tools"]]
    listing = {
        "about": "The tools of the development Gateway MCP proxy (scripts/dev-gateway-mcp.py), made by `python3 -I scripts/dev-gateway-mcp.py "
                 "--write-tools` from a running development instance; scripts/check_dev_mcp_tools.py fails when the Gateway's golden of MCP tools "
                 "changed since.",
        "goldens": {GOLDEN: hashlib.sha256((root / GOLDEN).read_bytes()).hexdigest()},
        "tools": entries,
    }
    out.write_text(json.dumps(listing, indent=2, ensure_ascii=False) + "\n", encoding="utf-8")
    print(f"dev-gateway-mcp: {len(entries)} tools written to {out.relative_to(root) if out.is_relative_to(root) else out}")
    return 0


def main(argv: list[str]) -> int:
    errors = (dev_mcp.NotRunning, dev_mcp.Refused)
    if argv[:1] == ["--end-user-token"] and len(argv) > 1:
        try:
            return end_user_token(argv[1:])
        except errors as error:
            print(f"dev-gateway-mcp: {error}", file=sys.stderr)
            return 1
    if argv == ["--write-tools"]:
        try:
            return write_tools()
        except errors as error:
            print(f"dev-gateway-mcp: {error}; start the instance first (scripts/dev-instance.sh start)", file=sys.stderr)
            return 1
    if argv:
        print("usage: python3 -I scripts/dev-gateway-mcp.py [--end-user-token <program ...> | --write-tools]", file=sys.stderr)
        return 2
    dev_mcp.serve(Proxy())
    return 0


if __name__ == "__main__":
    sys.exit(main(sys.argv[1:]))
