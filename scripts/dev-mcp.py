#!/usr/bin/env python3
"""The development MCP forwarder: a stdio MCP server, for a Claude Code session on this checkout, that forwards each tool call to the MCP endpoints of
the development instance `scripts/dev-instance.sh` runs: the console's `/mcp`, as the console's administrator. Development only: it ships in no release.

The tools it lists are the committed list `scripts/dev-mcp-tools.json`, so a session sees them from its start, before the instance runs:

  * the console's own operations under their names (`user_list`, `approval_status`);
  * the operations of a server the console manages, as `<operation>_on_<service>` (`project_list_on_workspace`, `semantic_model_list_on_gateway`):
    the console names them after the server's name, which in the development instance is the machine's, so the forwarder finds the server of that
    service in the console's `instances.yaml` and calls the console's own name for the tool.

Nothing of the Gateway's `mcp` module is listed: that module is what an end user's agent sees, and it is not mixed with the console's tools.

A call goes to the address the service pinned in its settings file under `.dev/`, which must be a loopback address, over TLS that trusts only the
instance's own certificates: the console's (its SHA-256 in `.dev/run/console.sha256`, written by `start`) and those the console pinned when the
servers joined it (`.dev/server/instances.yaml`). It signs in with the token `start` wrote, `.dev/console-token` (an MCP client of the development
administrator). When the instance does not
answer, the call returns the tool error "the development instance is not running; run `scripts/dev-instance.sh start`". The forwarder never starts
the instance.

Other modes, for `scripts/dev-instance.sh` and for keeping the list current:

  python3 -I scripts/dev-mcp.py --console-token   makes `.dev/console-token` when it is missing or refused (start runs it)
  python3 -I scripts/dev-mcp.py --write-tools     writes `scripts/dev-mcp-tools.json` from the running instance, with the checksums of the goldens of
                                                  MCP tools it was made with (scripts/check_dev_mcp_tools.py fails when a golden changed since)
  python3 -I scripts/dev-mcp.py --approvals       lists the steps that wait for the development administrator, in the console's inbox and the
                                                  Gateway's mcp inbox (`scripts/dev-instance.sh approvals`)
  python3 -I scripts/dev-mcp.py --approve <id>    answers one as that person (`approve`, and `deny` with --deny), never with a token
"""
import hashlib
import http.client
import json
import os
import re
import ssl
import subprocess
import sys
from datetime import datetime
from pathlib import Path

ROOT = Path(__file__).resolve().parent.parent
TOOLS_FILE = ROOT / "scripts" / "dev-mcp-tools.json"
VERSION = "1"
PROTOCOLS = ("2025-06-18", "2025-03-26", "2024-11-05")
NOT_RUNNING = "the development instance is not running; run `scripts/dev-instance.sh start`"

# The goldens of MCP tools the list is made with: per service, its file (one line per tool: the name, two spaces, the traits).
GOLDENS = {
    "console": "DbDataKit/tests/DbDataKit.Server.Tests/golden/mcp-tools.txt",
    "gateway": "DbDataGateway/tests/DbDataGateway.Tests/Hosting/Golden/mcp-tools.txt",
    "runner": "DbDataRunner/tests/DbDataRunner.Tests/golden/mcp-tools.txt",
    "workspace": "DbDataWorkspace/tests/DbDataWorkspace.Tests/golden/mcp-tools.txt",
}

# The development MCP client the forwarder signs in to the console with, and the external model connection it is registered through.
CLIENT = "development-session"
CONNECTION = "development-agents"
CONNECTION_FILE = """schema: connection/2
kind: model-provider
name: development-agents
model_provider:
  provider: external
  locality: cloud
"""


class NotRunning(Exception):
    """The instance, or the service a tool is on, does not answer; the message says what was missing."""


class Refused(Exception):
    """The service answered and refused: a certificate that is not the instance's, a token it does not take."""


def dev(root: Path) -> Path:
    return root / ".dev"


def read(path: Path) -> str | None:
    try:
        return path.read_text(encoding="utf-8")
    except OSError:
        return None


def yaml_listen(text: str, section: str | None) -> str | None:
    """The first address of a `listen:` line, at the top level or in a top-level section (`public`, `management`), as the services write it."""
    current = None
    for line in text.splitlines():
        if re.match(r"^[^\s#]", line):
            current = line.split(":", 1)[0].strip()
        stripped = line.strip()
        if not stripped.startswith("listen:"):
            continue
        top = not line[:1].isspace()
        if (section is None and top) or (section is not None and not top and current == section):
            value = stripped[len("listen:"):].strip().strip("[]").split(",")[0].strip().strip("\"'")
            return value or None
    return None


SETTINGS = {  # service -> (settings file under .dev, section of the listener its MCP endpoint is on, section of the listener it joined the console on)
    "console": ("server/settings.yaml", None, None),
    "gateway": ("gateway/config/server.yaml", "public", "management"),
    "runner": ("runner/server.yaml", None, None),
    "workspace": ("workspace/server.yaml", None, None),
}


def address(root: Path, service: str, joined: bool = False) -> str:
    file, section, join_section = SETTINGS[service]
    text = read(dev(root) / file)
    value = yaml_listen(text, join_section if joined else section) if text else None
    if not value:
        raise NotRunning(f"{service} has no address in .dev/{file}")
    value = value.replace("0.0.0.0", "127.0.0.1").replace("[::]", "[::1]")
    host = re.sub(r"^https://", "", value).split("/")[0].rsplit(":", 1)[0].strip("[]")
    if host not in ("localhost", "127.0.0.1", "::1"):
        raise Refused(f"{service} listens on {value}, which is not on this machine; the forwarder calls only the instance's loopback addresses")
    return value.rstrip("/")


def instances(root: Path) -> list[dict]:
    """The servers the console manages, in the order of `instances.yaml` (one flow mapping per line, as the console writes it)."""
    text = read(dev(root) / "server" / "instances.yaml") or ""
    found = []
    for line in text.splitlines():
        entry = {}
        for key in ("id", "name", "url"):
            m = re.search(rf"[{{,]\s*{key}:\s*('(?:[^']|'')*'|\"[^\"]*\"|[^,}}]*)", line)
            if m:
                value = m.group(1).strip()
                if value[:1] in ("'", '"'):
                    value = value[1:-1].replace("''", "'")
                entry[key] = value
        # the server's trust list: every certificate the console accepts from it (`certificates: [{fingerprint: ..., added: ...}, ...]`)
        entry["fingerprints"] = re.findall(r"\{\s*fingerprint:\s*'?\"?([0-9A-Fa-f:sha]+)", line)
        if "id" in entry and "url" in entry:
            found.append(entry)
    return found


def fingerprints(root: Path) -> set[str]:
    """The SHA-256 of each certificate of the instance: the console's and those on the trust list of each server it manages."""
    known = {f.lower().removeprefix("sha256:") for e in instances(root) for f in e["fingerprints"]}
    console = (read(dev(root) / "run" / "console.sha256") or "").strip().lower().removeprefix("sha256:")
    if console:
        known.add(console)
    return known


def server_word(name: str) -> str:
    """A server's name as the console writes it in a tool's name (`RelayedOperation.ServerName`): letters and digits, anything else one hyphen."""
    text = ""
    for c in name.strip().lower():
        if "a" <= c <= "z" or "0" <= c <= "9":
            text += c
        elif text and text[-1] != "-":
            text += "-"
    word = text.rstrip("-")
    if word and "a" <= word[0] <= "z":
        return word
    return "server" if not word else "server-" + word


def port_of(url: str) -> str:
    return re.sub(r"^https?://", "", url).split("/")[0].rsplit(":", 1)[-1]


def server_of(root: Path, service: str) -> str:
    """The word the console names the server of a service by in its tools: its name, or its id when an earlier server's name reads the same."""
    port = port_of(address(root, service, joined=True))
    seen = set()
    for entry in instances(root):
        word = server_word(entry.get("name") or entry["id"])
        if word in seen:
            word = server_word(entry["id"])
        seen.add(word)
        if port_of(entry["url"]) == port:
            return word.replace("-", "_")
    raise NotRunning(f"{service} has not joined the console of .dev/server")


def request(method: str, url: str, body: dict | None, token: str | None, known: set[str], timeout: float = 120) -> tuple[int, object]:
    """One HTTPS request over TLS that trusts only a certificate whose SHA-256 is in `known`, checked before anything is sent; the status and the JSON
    answer. No proxy: the instance is on this machine."""
    context = ssl.SSLContext(ssl.PROTOCOL_TLS_CLIENT)
    context.check_hostname = False
    context.verify_mode = ssl.CERT_NONE  # the certificate is checked by its fingerprint instead: the instance's certificates are self-signed
    host_port = re.sub(r"^https://", "", url).split("/")[0]
    host, _, port = host_port.rpartition(":")
    path = "/" + url.split("/", 3)[3] if url.count("/") >= 3 else "/"
    connection = http.client.HTTPSConnection(host.strip("[]"), int(port), context=context, timeout=timeout)
    try:
        connection.connect()
        seen = hashlib.sha256(connection.sock.getpeercert(binary_form=True)).hexdigest()
        if seen not in known:
            raise Refused(f"{host_port} answered with a certificate ({seen}) that is not one of the development instance's")
        headers = {"Accept": "application/json"}
        data = None
        if body is not None:
            data = json.dumps(body).encode("utf-8")
            headers["Content-Type"] = "application/json"
        if token:
            headers["Authorization"] = f"Bearer {token}"
        connection.request(method, path, body=data, headers=headers)
        answer = connection.getresponse()
        text = answer.read().decode("utf-8", "replace")
    except (OSError, http.client.HTTPException) as error:
        raise NotRunning(f"{url} does not answer: {error}") from error
    finally:
        connection.close()
    try:
        return answer.status, json.loads(text) if text.strip() else None
    except ValueError:
        return answer.status, {"error": text.strip()}


def post(url: str, body: dict, token: str | None, known: set[str]) -> tuple[int, object]:
    return request("POST", url, body, token, known)


def get(url: str, known: set[str]) -> tuple[int, object]:
    return request("GET", url, None, None, known)


def token(root: Path, name: str) -> str | None:
    value = (read(dev(root) / name) or "").strip()
    return value or None


def endpoint(root: Path, route: str) -> tuple[str, str | None]:
    """The MCP endpoint of a route and the token to send. The one route is the console's."""
    if route != "console":
        raise Refused(f"the forwarder calls only the console's MCP endpoint, not the {route}'s")
    return address(root, "console") + "/mcp", token(root, "console-token")


class Forwarder:
    """Answers the MCP messages of one stdio session."""

    NAME = "dbdatakit-dev"
    WHAT = "forwarder"  # how an error names this server
    INSTRUCTIONS = ("The tools of the development instance this checkout runs (scripts/dev-instance.sh), as the development administrator. "
                    "A tool ending '_on_<service>' is a server's operation called through the console. "
                    "A tool that changes something waits for approval in the console's inbox (Agents page, Approvals, in the preview); ask "
                    "approval_status with the id you are given. If the instance is not running, run scripts/dev-instance.sh start.")

    def __init__(self, root: Path = ROOT, tools_file: Path = TOOLS_FILE):
        self.root = root
        listing = json.loads(tools_file.read_text(encoding="utf-8"))
        self.entries = {entry["tool"]["name"]: entry for entry in listing["tools"]}
        self.next_id = 0

    def handle(self, message: dict) -> dict | None:
        method = message.get("method")
        if "id" not in message:  # a notification: nothing is answered
            return None
        mid = message["id"]
        if method == "initialize":
            asked = (message.get("params") or {}).get("protocolVersion")
            return self.result(mid, {
                "protocolVersion": asked if asked in PROTOCOLS else PROTOCOLS[0],
                "capabilities": {"tools": {"listChanged": False}},
                "serverInfo": {"name": self.NAME, "version": VERSION},
                "instructions": self.INSTRUCTIONS,
            })
        if method == "ping":
            return self.result(mid, {})
        if method == "tools/list":
            return self.result(mid, {"tools": [entry["tool"] for entry in self.entries.values()]})
        if method == "tools/call":
            params = message.get("params") or {}
            return self.result(mid, self.call(params.get("name"), params.get("arguments") or {}))
        return {"jsonrpc": "2.0", "id": mid, "error": {"code": -32601, "message": f"The method '{method}' is not offered."}}

    @staticmethod
    def result(mid, value) -> dict:
        return {"jsonrpc": "2.0", "id": mid, "result": value}

    @staticmethod
    def tool_error(text: str) -> dict:
        return {"content": [{"type": "text", "text": text}], "isError": True}

    def remote_name(self, entry: dict) -> str:
        if entry.get("service"):
            return f"{entry['operation']}_on_{server_of(self.root, entry['service'])}"
        return entry["remote"]

    def target(self, entry: dict) -> tuple[str, str | None, str, str]:
        """Where a tool's call goes: the MCP endpoint, the token to send, the tool's name there, and what the errors call that endpoint."""
        url, bearer = endpoint(self.root, entry["route"])
        return url, bearer, self.remote_name(entry), entry["route"]

    def call(self, name, arguments) -> dict:
        entry = self.entries.get(name)
        if entry is None:
            return self.tool_error(f"There is no tool '{name}'.")
        who = entry.get("route", "")
        try:
            url, bearer, remote, who = self.target(entry)
            known = fingerprints(self.root)
            self.next_id += 1
            status, answer = post(url, {"jsonrpc": "2.0", "id": self.next_id, "method": "tools/call", "params": {"name": remote, "arguments": arguments}},
                                  bearer, known)
        except NotRunning:
            return self.tool_error(NOT_RUNNING)
        except Refused as refused:
            return self.tool_error(f"{refused}. If the instance was made again, run `scripts/dev-instance.sh start`.")
        if status in (401, 403):
            why = (answer or {}).get("error") if isinstance(answer, dict) else None
            return self.tool_error(f"The {who} refused the {self.WHAT}'s token ({status}{': ' + why if why else ''}); run `scripts/dev-instance.sh start`, which makes it again.")
        if not isinstance(answer, dict):
            return self.tool_error(f"The {who} answered {status} with no MCP answer.")
        if "error" in answer and isinstance(answer["error"], dict):
            return self.tool_error(f"The {who} answered: {answer['error'].get('message')}")
        if "result" in answer:
            return answer["result"]
        return self.tool_error(f"The {who} answered {status}: {json.dumps(answer)[:500]}")


def serve(forwarder: Forwarder, stdin=sys.stdin, stdout=sys.stdout) -> None:
    """MCP over stdio: one JSON-RPC message per line in, one answer per line out."""
    for line in stdin:
        if not line.strip():
            continue
        try:
            message = json.loads(line)
        except ValueError:
            answer = {"jsonrpc": "2.0", "id": None, "error": {"code": -32700, "message": "The line is not JSON."}}
        else:
            if isinstance(message, list):
                answers = [a for a in (forwarder.handle(m) for m in message if isinstance(m, dict)) if a is not None]
                answer = answers or None
            elif isinstance(message, dict):
                answer = forwarder.handle(message)
            else:
                answer = {"jsonrpc": "2.0", "id": None, "error": {"code": -32600, "message": "The message is not a JSON-RPC request."}}
        if answer is not None:
            stdout.write(json.dumps(answer) + "\n")
            stdout.flush()


# ---- start's token for the console ----

def console_fingerprint(root: Path) -> None:
    """Writes `.dev/run/console.sha256`, the SHA-256 of the console's certificate (`.dev/server/tls.pfx`, its password beside it), read with openssl."""
    folder = dev(root) / "server"
    pfx, password = folder / "tls.pfx", folder / "tls-pfx-password"
    if not pfx.exists() or not password.exists():
        raise NotRunning("the console has no certificate in .dev/server yet")
    try:
        pem = subprocess.run(["openssl", "pkcs12", "-in", str(pfx), "-passin", f"file:{password}", "-nokeys", "-clcerts"],
                             capture_output=True, check=True, timeout=30).stdout
        der = subprocess.run(["openssl", "x509", "-outform", "DER"], input=pem, capture_output=True, check=True, timeout=30).stdout
    except FileNotFoundError as error:
        raise Refused("openssl is not on the PATH: the forwarder reads the console's certificate with it") from error
    except subprocess.CalledProcessError as error:
        raise Refused(f"openssl could not read the console's certificate {pfx}: {error.stderr.decode('utf-8', 'replace').strip()}") from error
    target = dev(root) / "run" / "console.sha256"
    value = hashlib.sha256(der).hexdigest()
    if read(target) != value + "\n":
        target.parent.mkdir(parents=True, exist_ok=True)
        target.write_text(value + "\n", encoding="utf-8")


def console_token(root: Path = ROOT) -> int:
    """Makes `.dev/console-token` when it is missing or the console refuses it: the external model connection `development-agents`, the development
    administrator's MCP client `development-session` through it, and a token of that client. The console must run in development mode, where a request
    without credentials is the development administrator."""
    console_fingerprint(root)
    base = address(root, "console")
    known = fingerprints(root)
    path = dev(root) / "console-token"
    current = token(root, "console-token")
    if current:
        status, _ = post(base + "/mcp", {"jsonrpc": "2.0", "id": 1, "method": "tools/list"}, current, known)
        if status == 200:
            return 0
    connection = dev(root) / "server" / "connections" / f"{CONNECTION}.yml"
    if not connection.exists():
        connection.parent.mkdir(parents=True, exist_ok=True)
        connection.write_text(CONNECTION_FILE, encoding="utf-8")
    status, answer = post(base + "/api/agents/clients", {"name": CLIENT, "connection": CONNECTION,
                                                         "description": "The development MCP forwarder (scripts/dev-mcp.py)"}, None, known)
    if status == 409:
        status, listed = get(base + "/api/agents/clients", known)
        answer = next((c for c in listed or [] if isinstance(c, dict) and c.get("name") == CLIENT), None) if status == 200 else None
    if not isinstance(answer, dict) or not answer.get("id"):
        print(f"dev-mcp: the console registered no MCP client '{CLIENT}' ({status}: {answer})", file=sys.stderr)
        return 1
    status, issued = post(f"{base}/api/agents/clients/{answer['id']}/tokens", {"days": 365}, None, known)
    if status != 200 or not isinstance(issued, dict) or not issued.get("token"):
        print(f"dev-mcp: the console issued no token for '{CLIENT}' ({status}: {issued})", file=sys.stderr)
        return 1
    old = os.umask(0o077)
    try:
        path.unlink(missing_ok=True)
        path.write_text(issued["token"] + "\n", encoding="utf-8")
    finally:
        os.umask(old)
    return 0


# ---- the inbox, for `scripts/dev-instance.sh approvals|approve|deny` ----
#
# The steps that wait for the development administrator, for a session where nobody reaches the console's Approvals page: those of the console's
# inbox (`GET api/agents/approvals`: the steps asked on the console's MCP endpoint, a server's operation among them) and those of the Gateway's `mcp`
# module, read and answered through the console's relay (`relay/<gateway>/api/v1/mcp/approvals`), as the Approvals page does. Every request goes
# without credentials, so the console in development mode takes it as the development administrator, a person, and the answer is that person's. With
# no token and no management-token header the relay tells the Gateway that the person answered at the console's screen, which is the only answer the
# Gateway takes. The MCP client's token (`.dev/console-token`) and the Gateway's tokens (`.dev/token`, `.dev/gateway-end-user-token`) are never sent:
# an answer is a person's, and the console and the Gateway refuse those tokens on these routes anyway.

GUID = re.compile(r"[0-9a-fA-F]{8}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{12}")


def service_words(root: Path) -> dict[str, str]:
    """The word the console names each joined server by in its tools (`workspace_cb25`) -> the service."""
    words = {}
    for service in ("gateway", "runner", "workspace"):
        try:
            words[server_of(root, service)] = service
        except (NotRunning, Refused):
            pass
    return words


def where(tool: str, words: dict[str, str]) -> tuple[str, str]:
    """A step's operation and the server it runs on, from its tool's name (`project_create_on_workspace_cb25`)."""
    operation, _, word = tool.rpartition("_on_")
    if operation and word in words:
        return operation, f"the {words[word]} ({word.replace('_', '-')})"
    if operation:
        return operation, f"the server {word.replace('_', '-')}"
    return tool, "the console"


def joined_id(root: Path, service: str) -> str:
    """The id the console gave a service's server when it joined (`instances.yaml`), which its relay addresses it by."""
    port = port_of(address(root, service, joined=True))
    for entry in instances(root):
        if port_of(entry["url"]) == port:
            return entry["id"]
    raise NotRunning(f"{service} has not joined the console of .dev/server")


def console_steps(root: Path) -> list[dict]:
    status, rows = get(address(root, "console") + "/api/agents/approvals?pending=true", fingerprints(root))
    if status != 200 or not isinstance(rows, list):
        raise Refused(f"the console answered its inbox (api/agents/approvals) with {status}: {rows}")
    words = service_words(root)
    steps = []
    for row in rows:
        operation, server = where(row.get("tool") or "", words)
        step_id = row.get("id") or ""
        steps.append({"id": step_id, "operation": operation, "server": server, "what": row.get("preview") or "",
                      "asked": row.get("requestedAt") or "", "by": row.get("agent") or "",
                      "answer": lambda approve, step_id=step_id: (f"/api/agents/approvals/{step_id}", {"approve": approve})})
    return steps


def gateway_steps(root: Path) -> list[dict]:
    """The steps that wait in the Gateway's `mcp` inbox, read through the console's relay. None when no Gateway joined the console or its module is
    off (404); another answer is said on stderr, and the console's steps are still listed."""
    try:
        server = joined_id(root, "gateway")
        word = server_of(root, "gateway").replace("_", "-")
    except (NotRunning, Refused):
        return []
    status, answer = get(f"{address(root, 'console')}/relay/{server}/api/v1/mcp/approvals", fingerprints(root))
    if status == 404:
        return []
    if status != 200 or not isinstance(answer, dict) or not isinstance(answer.get("approvals"), list):
        why = answer.get("error") if isinstance(answer, dict) else answer
        print(f"dev-instance: the Gateway's mcp inbox was not read through the console's relay ({status}: {why})", file=sys.stderr)
        return []
    steps = []
    for row in answer["approvals"]:
        if row.get("status") != "pending":
            continue
        step_id = row.get("id") or ""
        steps.append({"id": step_id, "operation": row.get("tool") or "", "server": f"the gateway's mcp module ({word})",
                      "what": row.get("summary") or "", "asked": row.get("asked_at") or "", "by": row.get("agent") or "",
                      "answer": lambda approve, step_id=step_id: (
                          f"/relay/{server}/api/v1/mcp/approvals/{step_id}/{'approve' if approve else 'deny'}", {})})
    return steps


def asked_at(step: dict) -> tuple:
    """A step's time for the order: the console and the Gateway write their times with different precision, so they are compared as times."""
    try:
        text = re.sub(r"(\.\d{6})\d+", r"\1", step["asked"].replace("Z", "+00:00"))  # the Gateway writes seven digits of a second
        return (0, datetime.fromisoformat(text).timestamp(), step["asked"])
    except ValueError:
        return (1, 0.0, step["asked"])


def inbox(root: Path) -> list[dict]:
    """The pending steps of both inboxes, oldest first: {id, operation, server, what, asked, by, answer}."""
    return sorted(console_steps(root) + gateway_steps(root), key=asked_at)


def list_approvals(root: Path = ROOT) -> int:
    steps = inbox(root)
    if not steps:
        print("dev-instance: no step waits for the development administrator")
        return 0
    for step in steps:
        print(f"{step['id']}  {step['operation']} on {step['server']}")
        print(f"  {step['what']}")
        print(f"  asked {step['asked']}{' by ' + step['by'] if step['by'] else ''}")
    print(f"dev-instance: {len(steps)} waiting; scripts/dev-instance.sh approve <id> or deny <id> answers one, on the person's word")
    return 0


def answer(root: Path, step_id: str, approve: bool) -> int:
    """Answers one pending step as the development administrator, on the console's route or the Gateway's through the relay; an approved step runs then."""
    if not GUID.fullmatch(step_id or ""):
        print(f"dev-instance: '{step_id}' is not a step's id; scripts/dev-instance.sh approvals lists them", file=sys.stderr)
        return 2
    step = next((s for s in inbox(root) if s["id"].lower() == step_id.lower()), None)
    if step is None:
        print(f"dev-instance: no step {step_id} waits for the development administrator (it was answered, it expired, or it is not in "
              "scripts/dev-instance.sh approvals); nothing was answered", file=sys.stderr)
        return 1
    route, body = step["answer"](approve)
    status, result = post(address(root, "console") + route, body, None, fingerprints(root))
    if status != 200 or not isinstance(result, dict):
        why = result.get("error") if isinstance(result, dict) else result
        print(f"dev-instance: the {'Gateway' if route.startswith('/relay/') else 'console'} did not take the answer ({status}: {why}); "
              "nothing was answered", file=sys.stderr)
        return 1
    done = f"{step['id']}, {step['operation']} on {step['server']}"
    if not approve:
        print(f"dev-instance: denied {done}: it does not run")
        return 0
    if result.get("ran") is False:
        print(f"dev-instance: approved {done}, and it did not run: {result.get('error')}", file=sys.stderr)
        return 1
    print(f"dev-instance: approved {done}{': it ran' if result.get('ran') else ''}")
    return 0


# ---- the committed list ----

def golden_lines(root: Path, service: str) -> list[str]:
    text = read(root / GOLDENS[service]) or ""
    return [line.split()[0] for line in text.splitlines() if line.strip()]


def golden_sums(root: Path) -> dict:
    return {path: hashlib.sha256((root / path).read_bytes()).hexdigest() for path in GOLDENS.values()}


def tools_of(root: Path, route: str) -> list[dict]:
    url, bearer = endpoint(root, route)
    status, answer = post(url, {"jsonrpc": "2.0", "id": 1, "method": "tools/list"}, bearer, fingerprints(root))
    if status != 200 or not isinstance(answer, dict) or "result" not in answer:
        raise Refused(f"the {route} answered tools/list with {status}: {answer}")
    return answer["result"]["tools"]


def write_tools(root: Path = ROOT, out: Path = TOOLS_FILE) -> int:
    """The list of tools, made from the running instance: the console's tools, a server's under its service's name."""
    words = {}
    for service in ("gateway", "runner", "workspace"):
        try:
            words[server_of(root, service)] = service
        except NotRunning:
            pass
    entries = []
    for tool in tools_of(root, "console"):
        name = tool["name"]
        operation, _, server = name.rpartition("_on_")
        if operation and server in words:
            service = words[server]
            # the server's name is the machine's here: the list names the service instead, so it reads the same on every machine
            description = (tool.get("description") or "").replace(f"on the server {server.replace('_', '-')}", f"on the development {service}")
            tool = {**tool, "name": f"{operation}_on_{service}", "description": description}
            entries.append({"route": "console", "service": service, "operation": operation, "tool": tool})
        else:
            entries.append({"route": "console", "remote": name, "tool": tool})
    listing = {
        "about": "The tools of the development MCP forwarder (scripts/dev-mcp.py), made by `python3 -I scripts/dev-mcp.py --write-tools` from a running "
                 "development instance; scripts/check_dev_mcp_tools.py fails when a golden of MCP tools changed since.",
        "goldens": golden_sums(root),
        "tools": entries,
    }
    out.write_text(json.dumps(listing, indent=2, ensure_ascii=False) + "\n", encoding="utf-8")
    print(f"dev-mcp: {len(entries)} tools written to {out.relative_to(root) if out.is_relative_to(root) else out}")
    return 0


def main(argv: list[str]) -> int:
    if argv == ["--console-token"]:
        try:
            return console_token()
        except (NotRunning, Refused) as error:
            print(f"dev-mcp: {error}", file=sys.stderr)
            return 1
    if argv == ["--write-tools"]:
        try:
            return write_tools()
        except (NotRunning, Refused) as error:
            print(f"dev-mcp: {error}; start the instance first (scripts/dev-instance.sh start)", file=sys.stderr)
            return 1
    if argv == ["--approvals"] or (len(argv) == 2 and argv[0] in ("--approve", "--deny")):
        try:
            return list_approvals() if len(argv) == 1 else answer(ROOT, argv[1], argv[0] == "--approve")
        except NotRunning as error:
            print(f"dev-instance: {NOT_RUNNING} ({error})", file=sys.stderr)
            return 1
        except Refused as error:
            print(f"dev-instance: {error}", file=sys.stderr)
            return 1
    if argv:
        print("usage: python3 -I scripts/dev-mcp.py [--console-token | --write-tools | --approvals | --approve <id> | --deny <id>]", file=sys.stderr)
        return 2
    serve(Forwarder())
    return 0


if __name__ == "__main__":
    sys.exit(main(sys.argv[1:]))
