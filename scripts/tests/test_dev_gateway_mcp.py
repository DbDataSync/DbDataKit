"""scripts/dev-gateway-mcp.py, the development Gateway MCP proxy, driven over stdio as Claude Code drives it: the module's tools it lists with no
instance and with nothing of the console among them, the error a call gets while no instance runs, and calls forwarded to a fake HTTPS endpoint that
stands for the Gateway's mcp module, signed in with the end user's token and trusted by its certificate's fingerprint, with a fake console beside it that
no call reaches. Its --end-user-token, with a fake Gateway command line. And scripts/check_dev_mcp_tools.py on the proxy's list."""
import hashlib
import http.server
import json
import os
import shutil
import ssl
import subprocess
import sys
import tempfile
import threading
import unittest
from pathlib import Path

from fake_https import FakeHttpsServer
from test_dev_mcp import NOT_RUNNING, call, initialize

ROOT = Path(__file__).resolve().parents[2]
SCRIPT = ROOT / "scripts" / "dev-gateway-mcp.py"
FORWARDER = ROOT / "scripts" / "dev-mcp.py"
CHECK = ROOT / "scripts" / "check_dev_mcp_tools.py"
LIST = ROOT / "scripts" / "dev-gateway-mcp-tools.json"
CONSOLE_LIST = ROOT / "scripts" / "dev-mcp-tools.json"
GOLDEN = "DbDataGateway/tests/DbDataGateway.Tests/Hosting/Golden/mcp-tools.txt"


def converse(root: Path, *messages: dict, timeout: float = 60) -> list[dict]:
    """Sends the messages to a proxy started from `root`, one per line, and returns its answers in order."""
    text = "".join(json.dumps(m) + "\n" for m in messages)
    result = subprocess.run([sys.executable, "-I", str(root / "scripts" / "dev-gateway-mcp.py")], input=text, capture_output=True, text=True,
                            timeout=timeout)
    if result.returncode != 0:
        raise AssertionError(f"the proxy exited {result.returncode}: {result.stderr}")
    return [json.loads(line) for line in result.stdout.splitlines() if line.strip()]


def checkout() -> Path:
    """A folder with the proxy, the forwarder it takes its helpers from and the committed list, and no development instance."""
    root = Path(tempfile.mkdtemp())
    (root / "scripts").mkdir()
    for file in (SCRIPT, FORWARDER, LIST):
        shutil.copy(file, root / "scripts" / file.name)
    return root


class WithoutAnInstance(unittest.TestCase):
    def setUp(self):
        self.root = checkout()
        self.addCleanup(shutil.rmtree, self.root, True)

    def test_tools_list_is_the_modules_committed_list(self):
        answers = converse(self.root, *initialize(), {"jsonrpc": "2.0", "id": 1, "method": "tools/list"})
        self.assertEqual([0, 1], [a["id"] for a in answers], "the notification is not answered")
        self.assertEqual("dbdatakit-dev-gateway", answers[0]["result"]["serverInfo"]["name"])
        committed = json.loads(LIST.read_text(encoding="utf-8"))
        self.assertEqual([entry["tool"] for entry in committed["tools"]], answers[1]["result"]["tools"])
        names = [tool["name"] for tool in answers[1]["result"]["tools"]]
        self.assertEqual(len(names), len(set(names)), "each tool once")
        self.assertIn("semantic_model_list", names)
        self.assertIn("entity_row_write", names)
        self.assertIn("approval_status", names, "the module's own tool for a change that waits")

    def test_no_console_tool_is_in_the_list(self):
        committed = json.loads(LIST.read_text(encoding="utf-8"))
        self.assertEqual({"gateway-mcp"}, {entry["route"] for entry in committed["tools"]})
        names = {entry["tool"]["name"] for entry in committed["tools"]}
        self.assertEqual([], sorted(n for n in names if "_on_" in n), "no operation relayed by the console")
        console = {entry["tool"]["name"] for entry in json.loads(CONSOLE_LIST.read_text(encoding="utf-8"))["tools"]}
        self.assertEqual({"approval_status"}, names & console,
                         "only the name of the module's own approval_status is also one of the console's (the two servers are apart)")
        self.assertNotIn("data_source_list", names, "an administrator's operation of the Gateway is not offered to an end user")
        golden = {line.split()[0] for line in (ROOT / GOLDEN).read_text(encoding="utf-8").splitlines() if line.strip()}
        self.assertEqual(set(), names - golden - {"approval_status"}, "every other tool is one of the Gateway's operations")

    def test_a_call_says_the_instance_is_not_running(self):
        answers = converse(self.root, *initialize(), call(1, "semantic_model_list", {}))
        result = answers[1]["result"]
        self.assertTrue(result["isError"])
        self.assertEqual(NOT_RUNNING, result["content"][0]["text"])

    def test_a_console_tool_is_not_a_tool_here(self):
        answers = converse(self.root, call(1, "user_list", {}), call(2, "semantic_model_list_on_gateway", {}))
        for answer in answers:
            with self.subTest(answer["id"]):
                self.assertTrue(answer["result"]["isError"])
                self.assertIn("There is no tool", answer["result"]["content"][0]["text"])


class Module(http.server.BaseHTTPRequestHandler):
    """An MCP endpoint over HTTPS that takes one token: records each request, answers tools/list with one tool and a tools/call with the name and
    arguments it was given, and 401 to any other token."""

    def do_POST(self):
        body = json.loads(self.rfile.read(int(self.headers["Content-Length"])))
        self.server.seen.append({"path": self.path, "authorization": self.headers.get("Authorization"), "body": body})
        if self.headers.get("Authorization") != f"Bearer {self.server.accepted}":
            answer, status = {"error": "A token of the identity home is needed."}, 401
        elif body["method"] == "tools/list":
            answer, status = {"jsonrpc": "2.0", "id": body["id"], "result": {"tools": [{"name": "view_list", "inputSchema": {"type": "object"}}]}}, 200
        else:
            params = body["params"]
            text = f"{self.server.label} ran {params['name']} with {json.dumps(params['arguments'], sort_keys=True)}"
            answer, status = {"jsonrpc": "2.0", "id": body["id"], "result": {"content": [{"type": "text", "text": text}], "isError": False}}, 200
        data = json.dumps(answer).encode("utf-8")
        self.send_response(status)
        self.send_header("Content-Type", "application/json")
        self.send_header("Content-Length", str(len(data)))
        self.end_headers()
        self.wfile.write(data)

    def log_message(self, *args):
        pass


# The Gateway's command line, for --end-user-token: records each call and answers `identity <verb>` with a JSON document as the real one does.
FAKE_GATEWAY = """import json, os, sys
args = sys.argv[1:]
with open(os.environ["FAKE_LOG"], "a") as log:
    log.write(" ".join(args) + "\\n")
verb = args[1]
data, ok = {}, True
if verb == "service-account-list":
    data = {"accounts": [{"id": "sa-1", "name": "development-end-user", "tokens": 1}] if os.environ.get("FAKE_ACCOUNT") else []}
elif verb == "service-account-add":
    data = {"id": "sa-2", "name": "development-end-user"}
elif verb == "assign":
    data = {"user": args[args.index("--user") + 1], "target": "server", "roles": ["viewer", "author"]}
elif verb == "token-create":
    ok = not os.environ.get("FAKE_FAIL_TOKEN")
    data = {"id": "t-1", "token": "ddk_end_user", "user_name": "development-end-user"} if ok else {}
print(json.dumps({"schema": "dbdatakit-gateway.output/1", "command": "identity " + verb, "ok": ok, "exit_code": 0 if ok else 1, "data": data,
                  "messages": [], "errors": [] if ok else ["The home refused the token."]}))
sys.exit(0 if ok else 1)
"""


@unittest.skipUnless(shutil.which("openssl"), "openssl makes the fake endpoints' certificates")
class FakeServers(unittest.TestCase):
    """A development instance of fake endpoints: the Gateway's public listener with its mcp module, and the console (which no call may reach), with
    the settings files, the console's instances.yaml, the Gateway's certificate and the tokens start writes."""

    @classmethod
    def setUpClass(cls):
        cls.certs = Path(tempfile.mkdtemp())
        for name in ("console", "gateway", "stranger"):
            subprocess.run(["openssl", "req", "-x509", "-newkey", "ec", "-pkeyopt", "ec_paramgen_curve:P-256", "-nodes", "-subj", "/CN=localhost",
                            "-days", "1", "-keyout", str(cls.certs / f"{name}.key"), "-out", str(cls.certs / f"{name}.pem")],
                           check=True, capture_output=True)

    @classmethod
    def tearDownClass(cls):
        shutil.rmtree(cls.certs, True)

    def serve(self, label: str, cert: str, accepted: str):
        server = FakeHttpsServer(("127.0.0.1", 0), Module)
        context = ssl.SSLContext(ssl.PROTOCOL_TLS_SERVER)
        context.load_cert_chain(self.certs / f"{cert}.pem", self.certs / f"{cert}.key")
        server.socket = context.wrap_socket(server.socket, server_side=True)
        server.seen, server.label, server.accepted = [], label, accepted
        thread = threading.Thread(target=server.serve_forever, daemon=True)
        thread.start()
        self.addCleanup(server.server_close)
        self.addCleanup(server.shutdown)
        return server

    def der(self, cert: str) -> bytes:
        return ssl.PEM_cert_to_DER_cert((self.certs / f"{cert}.pem").read_text(encoding="ascii"))

    def fingerprint(self, cert: str) -> str:
        return hashlib.sha256(self.der(cert)).hexdigest()

    def setUp(self):
        self.root = checkout()
        self.addCleanup(shutil.rmtree, self.root, True)
        self.console = self.serve("console", "console", "ddk_console")
        self.gateway = self.serve("gateway", "gateway", "ddk_end_user")
        dev = self.root / ".dev"
        console_port, gateway_port = self.console.server_address[1], self.gateway.server_address[1]
        (dev / "server").mkdir(parents=True)
        (dev / "server" / "settings.yaml").write_text(f"listen: [https://localhost:{console_port}]\n", encoding="utf-8")
        (dev / "gateway" / "config").mkdir(parents=True)
        (dev / "gateway" / "config" / "server.yaml").write_text(
            "instanceId: gateway-74bc\nschemaVersion: 2\n"
            f'public:\n  listen: "https://127.0.0.1:{gateway_port}"\nflightsql:\n  listen: "https://127.0.0.1:7821"\nmanagement:\n  listen: "https://127.0.0.1:7822"\n',
            encoding="utf-8")
        (dev / "server" / "instances.yaml").write_text(
            "instances:\n"
            "  - {id: 0a1b2c, name: Dev-Box, url: 'https://127.0.0.1:7822/', peer: 'dbdatakit:gateway:dev-box:0a1b2c', apiVersion: 1, joined: '2026-12-02T10:00:00Z'}\n",
            encoding="utf-8")
        # the certificate the Gateway serves on its public listener, beside its .pfx
        (dev / "gateway" / "dbdatagateway-selfsigned.cer").write_bytes(self.der("gateway"))
        (dev / "run").mkdir()
        (dev / "run" / "console.sha256").write_text(self.fingerprint("console") + "\n", encoding="utf-8")
        (dev / "console-token").write_text("ddk_console\n", encoding="utf-8")
        (dev / "token").write_text("ddk_development_administrator", encoding="utf-8")
        (dev / "gateway-end-user-token").write_text("ddk_end_user\n", encoding="utf-8")

    def text(self, answer: dict) -> str:
        return answer["result"]["content"][0]["text"]


class WithFakes(FakeServers):
    # ---- calls ----

    def test_a_tool_is_called_on_the_gateways_mcp_module_as_the_end_user(self):
        answers = converse(self.root, *initialize(), call(1, "semantic_model_list", {"limit": 5}))
        self.assertFalse(answers[1]["result"]["isError"])
        self.assertEqual('gateway ran semantic_model_list with {"limit": 5}', self.text(answers[1]), "the module's own name for the tool")
        seen = self.gateway.seen[-1]
        self.assertEqual("/-/mcp", seen["path"])
        self.assertEqual("Bearer ddk_end_user", seen["authorization"], "the end user's token, never the development administrator's")
        self.assertEqual("tools/call", seen["body"]["method"])
        self.assertEqual([], self.console.seen, "nothing goes to the console")

    def test_a_change_is_sent_to_the_module_which_puts_it_in_its_own_inbox(self):
        answers = converse(self.root, *initialize(), call(1, "entity_row_write", {"model": "territories", "changes": []}))
        self.assertEqual('gateway ran entity_row_write with {"changes": [], "model": "territories"}', self.text(answers[1]))
        self.assertEqual([], self.console.seen)

    def test_a_certificate_that_is_not_the_instances_is_refused_before_anything_is_sent(self):
        (self.root / ".dev" / "gateway" / "dbdatagateway-selfsigned.cer").write_bytes(self.der("stranger"))
        answers = converse(self.root, *initialize(), call(1, "view_list", {}))
        self.assertTrue(answers[1]["result"]["isError"])
        self.assertIn("not one of the development instance's", self.text(answers[1]))
        self.assertEqual([], self.gateway.seen)

    def test_an_address_off_this_machine_is_never_called(self):
        (self.root / ".dev" / "gateway" / "config" / "server.yaml").write_text('public:\n  listen: "https://gateway.example:443"\n', encoding="utf-8")
        answers = converse(self.root, *initialize(), call(1, "view_list", {}))
        self.assertTrue(answers[1]["result"]["isError"])
        self.assertIn("not on this machine", self.text(answers[1]))

    def test_a_refused_token_says_start_makes_it_again(self):
        (self.root / ".dev" / "gateway-end-user-token").write_text("ddk_revoked\n", encoding="utf-8")
        answers = converse(self.root, *initialize(), call(1, "view_list", {}))
        self.assertTrue(answers[1]["result"]["isError"])
        self.assertIn("The Gateway's mcp module refused the proxy's token (401", self.text(answers[1]))
        self.assertIn("scripts/dev-instance.sh start", self.text(answers[1]))

    def test_a_stopped_gateway_is_the_not_running_error(self):
        self.gateway.shutdown()
        self.gateway.server_close()
        answers = converse(self.root, *initialize(), call(1, "view_list", {}))
        self.assertEqual(NOT_RUNNING, self.text(answers[1]))

    # ---- --end-user-token ----

    def end_user_token(self, **env):
        fake = self.root / "fake-gateway.py"
        fake.write_text(FAKE_GATEWAY, encoding="utf-8")
        log = self.root / "gateway.log"
        result = subprocess.run([sys.executable, "-I", str(self.root / "scripts" / "dev-gateway-mcp.py"), "--end-user-token", sys.executable, str(fake)],
                                capture_output=True, text=True, timeout=60, env={**os.environ, "FAKE_LOG": str(log), **env})
        ran = log.read_text(encoding="utf-8").splitlines() if log.exists() else []
        return result, ran

    def test_a_token_the_module_takes_is_kept_and_nothing_runs(self):
        result, ran = self.end_user_token()
        self.assertEqual(0, result.returncode, result.stderr)
        self.assertEqual("", result.stdout + result.stderr)
        self.assertEqual([], ran)
        self.assertEqual("tools/list", self.gateway.seen[-1]["body"]["method"])

    def test_a_missing_token_makes_the_end_user_with_its_roles_and_a_token_of_it(self):
        token = self.root / ".dev" / "gateway-end-user-token"
        token.unlink()
        result, ran = self.end_user_token()
        self.assertEqual(0, result.returncode, result.stderr)
        repo = f"--repo {self.root / '.dev' / 'gateway'} --format json"
        self.assertEqual([
            f"identity service-account-list {repo}",
            "identity service-account-add --name development-end-user --description The end user of the development Gateway MCP proxy "
            f"(scripts/dev-gateway-mcp.py) {repo}",
            f"identity assign --user sa-2 --server gateway-74bc --roles viewer,author {repo}",
            f"identity token-create --account development-end-user --name development Gateway MCP proxy --days 365 {repo}",
        ], ran)
        self.assertEqual("ddk_end_user\n", token.read_text(encoding="utf-8"))
        self.assertEqual(0o600, token.stat().st_mode & 0o777, "only its owner reads the token")
        self.assertEqual("ddk_development_administrator", (self.root / ".dev" / "token").read_text(encoding="utf-8"), "the administrator's is left alone")

    def test_a_refused_token_gives_the_account_its_roles_again_and_a_new_token(self):
        (self.root / ".dev" / "gateway-end-user-token").write_text("ddk_revoked\n", encoding="utf-8")
        result, ran = self.end_user_token(FAKE_ACCOUNT="1")
        self.assertEqual(0, result.returncode, result.stderr)
        self.assertEqual(["service-account-list", "assign", "token-create"], [line.split()[1] for line in ran], "the account is there: it is not made again")
        self.assertIn("--user sa-1 ", ran[1])
        self.assertEqual("ddk_end_user\n", (self.root / ".dev" / "gateway-end-user-token").read_text(encoding="utf-8"))

    def test_a_command_that_fails_is_named_and_no_token_is_written(self):
        (self.root / ".dev" / "gateway-end-user-token").unlink()
        result, _ = self.end_user_token(FAKE_FAIL_TOKEN="1")
        self.assertEqual(1, result.returncode)
        self.assertIn("dev-gateway-mcp: `identity token-create` of the Gateway failed (1): The home refused the token.", result.stderr)
        self.assertFalse((self.root / ".dev" / "gateway-end-user-token").exists())


class Reply(http.server.BaseHTTPRequestHandler):
    def answer(self, status: int, value) -> None:
        data = json.dumps(value).encode("utf-8")
        self.send_response(status)
        self.send_header("Content-Type", "application/json")
        self.send_header("Content-Length", str(len(data)))
        self.end_headers()
        self.wfile.write(data)

    def log_message(self, *args):
        pass


class InboxModule(Reply):
    """The Gateway's mcp module with its own inbox: a tool call with the end user's token that changes something waits (`pending approval <id>`), and
    `approval_status` says where the end user's step stands. The inbox is shared with the console's fake relay, which answers it."""

    def do_POST(self):
        body = json.loads(self.rfile.read(int(self.headers["Content-Length"])))
        state = self.server.state
        state.gateway_seen.append({"path": self.path, "authorization": self.headers.get("Authorization")})
        if self.path != "/-/mcp" or self.headers.get("Authorization") != "Bearer ddk_end_user":
            self.answer(401, {"error": "A token of the identity home is needed."})
            return
        name, arguments = body["params"]["name"], body["params"]["arguments"]
        if name == "approval_status":
            step = state.steps[arguments["id"]]
            value = {"id": step["id"], "status": step["status"], "tool": step["tool"], "summary": step["summary"]}
            if step["status"] == "approved":
                value["ran"] = True
            result = {"content": [{"type": "text", "text": json.dumps(value)}], "structuredContent": value, "isError": False}
        else:
            state.counter += 1
            step_id = f"01a24776-7fba-7f8a-9c3e-{state.counter:012d}"
            state.steps[step_id] = {"id": step_id, "status": "pending", "tool": name, "summary": f"Save a dashboard '{arguments['name']}' as a draft.",
                                    "asked_by": "sa-end-user", "agent": "development-end-user", "arguments": arguments,
                                    "asked_at": f"2026-12-12T09:0{state.counter}:43.1234567+00:00"}
            value = {"status": "pending", "approval": step_id, "expires_in_minutes": 60}
            result = {"content": [{"type": "text", "text": f"pending approval {step_id}"}], "structuredContent": value, "isError": False}
        self.answer(200, {"jsonrpc": "2.0", "id": body["id"], "result": result})


class RelayConsole(Reply):
    """The console in development mode: its own inbox (`api/agents/approvals`, one older step of the console's MCP endpoint) and its relay to the
    Gateway's management API (`relay/<gateway id>/api/v1/mcp/approvals`), which lists and answers the Gateway's steps. As the console's relay and the
    Gateway do, an answer counts only from a request with no token and no management-token header: the person at the console's screen."""

    def at_screen(self) -> bool:
        state = self.server.state
        state.console_seen.append({"path": self.path, "authorization": self.headers.get("Authorization"),
                                   "management": self.headers.get("X-DbData-Token")})
        if self.headers.get("Authorization") or self.headers.get("X-DbData-Token"):
            self.answer(403, {"error": "Only a person signed in to a console answers an agent's step."})
            return False
        return True

    def do_GET(self):
        if not self.at_screen():
            return
        state = self.server.state
        if self.path == "/api/agents/approvals?pending=true":
            self.answer(200, [state.console_step])
        elif self.path == f"/relay/{state.gateway_id}/api/v1/mcp/approvals" and state.module_on:
            self.answer(200, {"approvals": [{k: v for k, v in s.items() if k != "arguments"} for s in state.steps.values() if s["status"] == "pending"]})
        else:
            self.answer(404, {"error": "There is no such route."})

    def do_POST(self):
        self.rfile.read(int(self.headers.get("Content-Length") or 0))
        if not self.at_screen():
            return
        state = self.server.state
        prefix = f"/relay/{state.gateway_id}/api/v1/mcp/approvals/"
        if not self.path.startswith(prefix):
            self.answer(404, {"error": "There is no such route."})
            return
        step_id, verb = self.path[len(prefix):].split("/")
        step = state.steps.get(step_id)
        if step is None or step["status"] != "pending":
            self.answer(409, {"error": "That request is not waiting."})
            return
        if verb == "deny":
            step["status"] = "denied"
            self.answer(200, {"id": step_id, "status": "denied"})
            return
        step["status"] = "approved"
        state.ran.append(step["arguments"])
        self.answer(200, {"id": step_id, "status": "approved", "ran": True, "result": {"saved": step["arguments"]["name"]}})


@unittest.skipUnless(shutil.which("bash"), "bash runs scripts/dev-instance.sh")
class GatewayApprovalsFromTheChat(FakeServers):
    """`scripts/dev-instance.sh approvals | approve <id> | deny <id>` on the Gateway's mcp inbox: a write through the development Gateway MCP proxy
    waits, `approvals` lists it beside the console's own steps, `approve` answers it through the console's relay and the proxy's `approval_status`
    says it ran; `deny` leaves it not run. Every answer goes to the console as the person at its screen, with no token, and nothing of it reaches the
    Gateway's public listener."""

    def setUp(self):
        super().setUp()
        shutil.copy(ROOT / "scripts" / "dev-instance.sh", self.root / "scripts" / "dev-instance.sh")
        state = type("State", (), {})()
        state.steps, state.ran, state.counter, state.gateway_seen, state.console_seen = {}, [], 0, [], []
        state.gateway_id, state.module_on = "0a1b2c", True
        state.console_step = {"id": "01a26199-e8ab-786b-803e-4d127addf323", "person": "00000000000000000000000000000d0a", "agent": "development-session",
                              "tool": "user_update", "preview": "user update {}", "status": "pending", "requestedAt": "2026-12-12T08:59:00+00:00"}
        self.state = state
        for server, handler in ((self.console, RelayConsole), (self.gateway, InboxModule)):
            server.RequestHandlerClass = handler
            server.state = state

    def instance(self, *args: str) -> subprocess.CompletedProcess:
        return subprocess.run(["bash", str(self.root / "scripts" / "dev-instance.sh"), *args], capture_output=True, text=True, timeout=60)

    def ask(self, name: str) -> str:
        answers = converse(self.root, *initialize(), call(1, "dashboard_draft", {"name": name, "document": {}}))
        text = self.text(answers[1])
        self.assertTrue(text.startswith("pending approval "), text)
        return text.removeprefix("pending approval ")

    def status(self, step_id: str) -> dict:
        return converse(self.root, *initialize(), call(1, "approval_status", {"id": step_id}))[1]["result"]["structuredContent"]

    def test_a_waiting_write_is_listed_approve_runs_it_through_the_relay_and_deny_leaves_it_not_run(self):
        notes, other = self.ask("notes"), self.ask("other")
        self.assertEqual([], self.state.ran, "nothing runs before the person's answer")

        listed = self.instance("approvals")
        self.assertEqual(0, listed.returncode, listed.stderr)
        lines = listed.stdout.splitlines()
        console_step = self.state.console_step["id"]
        self.assertIn(f"{console_step}  user_update on the console", lines[0], "the console's own steps are still listed, oldest first")
        self.assertIn(f"{notes}  dashboard_draft on the gateway's mcp module (dev-box)", listed.stdout)
        self.assertIn(f"{other}  dashboard_draft on the gateway's mcp module (dev-box)", listed.stdout)
        self.assertIn("Save a dashboard 'notes' as a draft.", listed.stdout)
        self.assertIn("by development-end-user", listed.stdout)
        self.assertIn("3 waiting", listed.stdout)

        approved = self.instance("approve", notes)
        self.assertEqual(0, approved.returncode, approved.stderr)
        self.assertIn(f"approved {notes}, dashboard_draft on the gateway's mcp module (dev-box): it ran", approved.stdout)
        self.assertEqual([{"name": "notes", "document": {}}], self.state.ran)
        self.assertEqual({"status": "approved", "ran": True}, {k: self.status(notes)[k] for k in ("status", "ran")})

        denied = self.instance("deny", other)
        self.assertEqual(0, denied.returncode, denied.stderr)
        self.assertIn(f"denied {other}", denied.stdout)
        self.assertEqual(1, len(self.state.ran), "a denied step never runs")
        self.assertEqual("denied", self.status(other)["status"])

        answers = [s for s in self.state.console_seen if s["path"].endswith(("/approve", "/deny"))]
        self.assertEqual([f"/relay/0a1b2c/api/v1/mcp/approvals/{notes}/approve", f"/relay/0a1b2c/api/v1/mcp/approvals/{other}/deny"],
                         [s["path"] for s in answers], "each answer goes through the console's relay to the Gateway the console knows")
        self.assertTrue(all(s["authorization"] is None and s["management"] is None for s in self.state.console_seen),
                        "the inbox is read and answered as the person at the console's screen, never with a token")
        self.assertEqual({"/-/mcp"}, {s["path"] for s in self.state.gateway_seen}, "only the proxy's calls reach the Gateway's public listener")
        self.assertTrue(all(s["authorization"] == "Bearer ddk_end_user" for s in self.state.gateway_seen))

    def test_an_answer_the_gateway_refuses_is_said_and_nothing_ran(self):
        notes = self.ask("notes")
        original = RelayConsole.do_POST

        def refuse(handler):
            handler.rfile.read(int(handler.headers.get("Content-Length") or 0))
            handler.answer(403, {"error": "Only a person signed in to a console answers an agent's step."})
        RelayConsole.do_POST = refuse
        self.addCleanup(setattr, RelayConsole, "do_POST", original)

        refused = self.instance("approve", notes)
        self.assertEqual(1, refused.returncode)
        self.assertIn("the Gateway did not take the answer (403: Only a person signed in to a console answers an agent's step.)", refused.stderr)
        self.assertEqual([], self.state.ran)
        self.assertEqual("pending", self.status(notes)["status"])

    def test_a_gateway_without_the_module_or_not_joined_leaves_the_consoles_steps(self):
        self.ask("notes")
        self.state.module_on = False
        listed = self.instance("approvals")
        self.assertEqual(0, listed.returncode, listed.stderr)
        self.assertIn("1 waiting", listed.stdout)
        self.assertEqual("", listed.stderr, "a Gateway without the mcp module has no steps to show")

        self.state.module_on = True
        (self.root / ".dev" / "server" / "instances.yaml").write_text("instances:\n", encoding="utf-8")
        before = len(self.state.console_seen)
        listed = self.instance("approvals")
        self.assertEqual(0, listed.returncode, listed.stderr)
        self.assertIn("1 waiting", listed.stdout)
        self.assertEqual(["/api/agents/approvals?pending=true"], [s["path"] for s in self.state.console_seen[before:]],
                         "a Gateway that has not joined the console is not asked")


class TheCheck(unittest.TestCase):
    """scripts/check_dev_mcp_tools.py on the proxy's list, in a copy of the files it reads."""

    def setUp(self):
        self.root = Path(tempfile.mkdtemp())
        self.addCleanup(shutil.rmtree, self.root, True)
        for path in json.loads(CONSOLE_LIST.read_text(encoding="utf-8"))["goldens"]:
            (self.root / path).parent.mkdir(parents=True, exist_ok=True)
            shutil.copy(ROOT / path, self.root / path)
        (self.root / "scripts").mkdir(exist_ok=True)
        shutil.copy(CONSOLE_LIST, self.root / "scripts" / CONSOLE_LIST.name)
        shutil.copy(LIST, self.root / "scripts" / LIST.name)

    def check(self):
        return subprocess.run([sys.executable, "-I", str(CHECK), str(self.root)], capture_output=True, text=True, timeout=60)

    def listing(self) -> dict:
        return json.loads((self.root / "scripts" / LIST.name).read_text(encoding="utf-8"))

    def test_a_changed_gateway_golden_names_both_lists(self):
        self.assertEqual(0, self.check().returncode, self.check().stderr)
        golden = self.root / GOLDEN
        golden.write_text(golden.read_text(encoding="utf-8") + "view_rename  reads-definitions,writes-definitions\n", encoding="utf-8")
        result = self.check()
        self.assertEqual(1, result.returncode)
        self.assertIn(f"{GOLDEN} changed since scripts/dev-gateway-mcp-tools.json was made", result.stderr)
        self.assertIn("python3 -I scripts/dev-gateway-mcp.py --write-tools", result.stderr)
        self.assertIn(f"{GOLDEN} changed since scripts/dev-mcp-tools.json was made", result.stderr)

    def test_a_tool_that_left_the_golden_fails(self):
        listing = self.listing()
        listing["tools"].append({"route": "gateway-mcp", "remote": "view_rename", "tool": {"name": "view_rename", "inputSchema": {"type": "object"}}})
        (self.root / "scripts" / LIST.name).write_text(json.dumps(listing), encoding="utf-8")
        result = self.check()
        self.assertEqual(1, result.returncode)
        self.assertIn(f"'view_rename' is not a line of {GOLDEN}", result.stderr)

    def test_a_tool_sent_anywhere_but_the_module_fails(self):
        listing = self.listing()
        listing["tools"].append({"route": "console", "remote": "user_list", "tool": {"name": "user_list", "inputSchema": {"type": "object"}}})
        (self.root / "scripts" / LIST.name).write_text(json.dumps(listing), encoding="utf-8")
        result = self.check()
        self.assertEqual(1, result.returncode)
        self.assertIn("offers 'user_list' on the route 'console': the proxy calls only the Gateway's mcp module", result.stderr)


if __name__ == "__main__":
    unittest.main()
