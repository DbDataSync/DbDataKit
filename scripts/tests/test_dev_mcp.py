"""scripts/dev-mcp.py, the development MCP forwarder, driven over stdio as Claude Code drives it: the tools it lists with no instance, the error a call
gets while no instance runs, and calls forwarded to a fake HTTPS endpoint that stands for the console's MCP endpoint, trusted by its certificate's
fingerprint, with a fake Gateway listener beside it that no call reaches. And scripts/check_dev_mcp_tools.py, which fails when a golden of MCP tools changed and the list did not."""
import hashlib
import http.server
import json
import shutil
import ssl
import subprocess
import sys
import tempfile
import threading
import unittest
from pathlib import Path

ROOT = Path(__file__).resolve().parents[2]
SCRIPT = ROOT / "scripts" / "dev-mcp.py"
CHECK = ROOT / "scripts" / "check_dev_mcp_tools.py"
LIST = ROOT / "scripts" / "dev-mcp-tools.json"
NOT_RUNNING = "the development instance is not running; run `scripts/dev-instance.sh start`"


def converse(root: Path, *messages: dict, timeout: float = 60) -> list[dict]:
    """Sends the messages to a forwarder started from `root`, one per line, and returns its answers in order."""
    text = "".join(json.dumps(m) + "\n" for m in messages)
    result = subprocess.run([sys.executable, "-I", str(root / "scripts" / "dev-mcp.py")], input=text, capture_output=True, text=True, timeout=timeout)
    if result.returncode != 0:
        raise AssertionError(f"the forwarder exited {result.returncode}: {result.stderr}")
    return [json.loads(line) for line in result.stdout.splitlines() if line.strip()]


def initialize() -> list[dict]:
    return [{"jsonrpc": "2.0", "id": 0, "method": "initialize", "params": {"protocolVersion": "2025-06-18", "capabilities": {},
                                                                          "clientInfo": {"name": "test", "version": "1"}}},
            {"jsonrpc": "2.0", "method": "notifications/initialized"}]


def call(mid: int, name: str, arguments: dict) -> dict:
    return {"jsonrpc": "2.0", "id": mid, "method": "tools/call", "params": {"name": name, "arguments": arguments}}


def checkout() -> Path:
    """A folder with the forwarder and the committed list, and no development instance."""
    root = Path(tempfile.mkdtemp())
    (root / "scripts").mkdir()
    shutil.copy(SCRIPT, root / "scripts" / "dev-mcp.py")
    shutil.copy(LIST, root / "scripts" / "dev-mcp-tools.json")
    return root


class WithoutAnInstance(unittest.TestCase):
    def setUp(self):
        self.root = checkout()
        self.addCleanup(shutil.rmtree, self.root, True)

    def test_tools_list_is_the_committed_list(self):
        answers = converse(self.root, *initialize(), {"jsonrpc": "2.0", "id": 1, "method": "tools/list"})
        self.assertEqual([0, 1], [a["id"] for a in answers], "the notification is not answered")
        init = answers[0]["result"]
        self.assertEqual("2025-06-18", init["protocolVersion"])
        self.assertIn("tools", init["capabilities"])
        committed = json.loads(LIST.read_text(encoding="utf-8"))
        self.assertEqual([entry["tool"] for entry in committed["tools"]], answers[1]["result"]["tools"])
        names = [tool["name"] for tool in answers[1]["result"]["tools"]]
        self.assertEqual(len(names), len(set(names)), "each tool once")
        for tool in answers[1]["result"]["tools"]:
            with self.subTest(tool["name"]):
                self.assertIn("inputSchema", tool)

    def test_the_list_is_the_consoles_with_nothing_of_the_gateways_mcp_module(self):
        committed = json.loads(LIST.read_text(encoding="utf-8"))
        self.assertEqual({"console"}, {entry["route"] for entry in committed["tools"]})
        self.assertEqual([], [entry["tool"]["name"] for entry in committed["tools"] if entry["tool"]["name"].startswith("gateway_")])
        self.assertIn("semantic_model_list_on_gateway", [entry["tool"]["name"] for entry in committed["tools"]],
                      "the Gateway's operations stay, called through the console")

    def test_a_call_says_the_instance_is_not_running(self):
        name = json.loads(LIST.read_text(encoding="utf-8"))["tools"][0]["tool"]["name"]
        answers = converse(self.root, *initialize(), call(1, name, {}))
        result = answers[1]["result"]
        self.assertTrue(result["isError"])
        self.assertEqual(NOT_RUNNING, result["content"][0]["text"])

    def test_an_unknown_method_and_an_unknown_tool_are_refused(self):
        answers = converse(self.root, {"jsonrpc": "2.0", "id": 1, "method": "resources/list"}, call(2, "no_such_tool", {}))
        self.assertEqual(-32601, answers[0]["error"]["code"])
        self.assertTrue(answers[1]["result"]["isError"])


class Fake(http.server.BaseHTTPRequestHandler):
    """An MCP endpoint over HTTPS: records each request and answers a tools/call with the name and arguments it was given."""

    def do_POST(self):
        body = json.loads(self.rfile.read(int(self.headers["Content-Length"])))
        self.server.seen.append({"path": self.path, "authorization": self.headers.get("Authorization"), "body": body})
        if self.server.status != 200:
            answer, status = {"error": "refused"}, self.server.status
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


@unittest.skipUnless(shutil.which("openssl"), "openssl makes the fake endpoints' certificates")
class Forwarding(unittest.TestCase):
    """A development instance of fake endpoints: the console on one port, the Gateway's public listener on another (which no call may reach), with the
    settings files, the console's instances.yaml and the tokens start writes."""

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

    def serve(self, label: str, cert: str):
        server = http.server.ThreadingHTTPServer(("127.0.0.1", 0), Fake)
        context = ssl.SSLContext(ssl.PROTOCOL_TLS_SERVER)
        context.load_cert_chain(self.certs / f"{cert}.pem", self.certs / f"{cert}.key")
        server.socket = context.wrap_socket(server.socket, server_side=True)
        server.seen, server.label, server.status = [], label, 200
        thread = threading.Thread(target=server.serve_forever, daemon=True)
        thread.start()
        self.addCleanup(server.server_close)
        self.addCleanup(server.shutdown)
        return server

    def fingerprint(self, cert: str) -> str:
        der = ssl.PEM_cert_to_DER_cert((self.certs / f"{cert}.pem").read_text(encoding="ascii"))
        return hashlib.sha256(der).hexdigest()

    def setUp(self):
        self.root = checkout()
        self.addCleanup(shutil.rmtree, self.root, True)
        self.console = self.serve("console", "console")
        self.gateway = self.serve("gateway", "gateway")
        dev = self.root / ".dev"
        console_port, gateway_port = self.console.server_address[1], self.gateway.server_address[1]
        (dev / "server").mkdir(parents=True)
        (dev / "server" / "settings.yaml").write_text(f"listen: [https://localhost:{console_port}]\n", encoding="utf-8")
        (dev / "gateway" / "config").mkdir(parents=True)
        (dev / "gateway" / "config" / "server.yaml").write_text(
            f'public:\n  listen: "https://127.0.0.1:{gateway_port}"\nflightsql:\n  listen: "https://127.0.0.1:7821"\nmanagement:\n  listen: "https://127.0.0.1:7822"\n',
            encoding="utf-8")
        (dev / "workspace").mkdir()
        (dev / "workspace" / "server.yaml").write_text("listen: https://127.0.0.1:7860\n", encoding="utf-8")
        (dev / "runner").mkdir()
        (dev / "runner" / "server.yaml").write_text("listen: https://127.0.0.1:7840\n", encoding="utf-8")
        # three servers on one machine share its name: the first keeps it, the others are named by their ids (as the console names them)
        (dev / "server" / "instances.yaml").write_text(
            "instances:\n"
            f"  - {{id: 0a1b2c, name: Dev-Box, url: 'https://127.0.0.1:7822/', fingerprint: {self.fingerprint('gateway')}, apiVersion: 1, paired: '2026-12-02T10:00:00Z'}}\n"
            "  - {id: 3d4e5f, name: Dev-Box, url: 'https://127.0.0.1:7840/', fingerprint: 00, apiVersion: 1, paired: '2026-12-02T10:00:01Z'}\n"
            "  - {id: 9f8e7d, name: dev box, url: 'https://127.0.0.1:7860/', fingerprint: 00, apiVersion: 1, paired: '2026-12-02T10:00:02Z'}\n",
            encoding="utf-8")
        (dev / "run").mkdir()
        (dev / "run" / "console.sha256").write_text(self.fingerprint("console") + "\n", encoding="utf-8")
        (dev / "console-token").write_text("ddka_console\n", encoding="utf-8")
        (dev / "token").write_text("ddk_gateway", encoding="utf-8")
        listing = {"goldens": {}, "tools": [
            {"route": "console", "remote": "user_list", "tool": {"name": "user_list", "description": "d", "inputSchema": {"type": "object"}}},
            {"route": "console", "service": "workspace", "operation": "project_list",
             "tool": {"name": "project_list_on_workspace", "description": "d", "inputSchema": {"type": "object"}}},
            {"route": "console", "service": "gateway", "operation": "semantic_model_list",
             "tool": {"name": "semantic_model_list_on_gateway", "description": "d", "inputSchema": {"type": "object"}}},
            {"route": "gateway", "remote": "semantic_model_list",
             "tool": {"name": "gateway_semantic_model_list", "description": "d", "inputSchema": {"type": "object"}}},
        ]}
        (self.root / "scripts" / "dev-mcp-tools.json").write_text(json.dumps(listing), encoding="utf-8")

    def text(self, answer: dict) -> str:
        return answer["result"]["content"][0]["text"]

    def test_a_console_tool_is_forwarded_with_the_console_token(self):
        answers = converse(self.root, *initialize(), call(1, "user_list", {"limit": 5}))
        self.assertFalse(answers[1]["result"]["isError"])
        self.assertEqual('console ran user_list with {"limit": 5}', self.text(answers[1]))
        seen = self.console.seen[-1]
        self.assertEqual("/mcp", seen["path"])
        self.assertEqual("Bearer ddka_console", seen["authorization"])
        self.assertEqual("tools/call", seen["body"]["method"])
        self.assertEqual([], self.gateway.seen)

    def test_a_server_operation_is_called_by_the_name_the_console_gives_that_server(self):
        answers = converse(self.root, *initialize(), call(1, "project_list_on_workspace", {}))
        self.assertEqual("console ran project_list_on_server_9f8e7d with {}", self.text(answers[1]),
                         "the Workspace is the third server named after the machine: the console names it by its id, which starts with a digit")

    def test_a_gateway_operation_goes_through_the_console_and_never_to_the_gateway(self):
        answers = converse(self.root, *initialize(), call(1, "semantic_model_list_on_gateway", {"x": 1}))
        self.assertEqual('console ran semantic_model_list_on_dev_box with {"x": 1}', self.text(answers[1]))
        self.assertEqual("Bearer ddka_console", self.console.seen[-1]["authorization"])
        self.assertEqual([], self.gateway.seen)

    def test_a_tool_of_the_gateways_mcp_module_in_an_old_list_is_refused_and_nothing_reaches_the_gateway(self):
        answers = converse(self.root, *initialize(), call(1, "gateway_semantic_model_list", {}))
        self.assertTrue(answers[1]["result"]["isError"])
        self.assertIn("only the console's MCP endpoint", self.text(answers[1]))
        self.assertEqual([], self.gateway.seen)
        self.assertEqual([], self.console.seen)

    def test_a_certificate_that_is_not_the_instances_is_refused_before_anything_is_sent(self):
        (self.root / ".dev" / "run" / "console.sha256").write_text(self.fingerprint("stranger") + "\n", encoding="utf-8")
        answers = converse(self.root, *initialize(), call(1, "user_list", {}))
        self.assertTrue(answers[1]["result"]["isError"])
        self.assertIn("not one of the development instance's", self.text(answers[1]))
        self.assertEqual([], self.console.seen)

    def test_an_address_off_this_machine_is_never_called(self):
        (self.root / ".dev" / "server" / "settings.yaml").write_text("listen: [https://console.example:443]\n", encoding="utf-8")
        answers = converse(self.root, *initialize(), call(1, "user_list", {}))
        self.assertTrue(answers[1]["result"]["isError"])
        self.assertIn("not on this machine", self.text(answers[1]))

    def test_a_refused_token_says_start_makes_it_again(self):
        self.console.status = 401
        answers = converse(self.root, *initialize(), call(1, "user_list", {}))
        self.assertTrue(answers[1]["result"]["isError"])
        self.assertIn("refused the forwarder's token (401", self.text(answers[1]))
        self.assertIn("scripts/dev-instance.sh start", self.text(answers[1]))

    def test_a_stopped_service_is_the_not_running_error(self):
        self.console.shutdown()
        self.console.server_close()
        answers = converse(self.root, *initialize(), call(1, "user_list", {}))
        self.assertEqual(NOT_RUNNING, self.text(answers[1]))


class TheCheck(unittest.TestCase):
    def setUp(self):
        self.root = Path(tempfile.mkdtemp())
        self.addCleanup(shutil.rmtree, self.root, True)
        listing = json.loads(LIST.read_text(encoding="utf-8"))
        for path in listing["goldens"]:
            (self.root / path).parent.mkdir(parents=True, exist_ok=True)
            shutil.copy(ROOT / path, self.root / path)
        (self.root / "scripts").mkdir(exist_ok=True)
        shutil.copy(LIST, self.root / "scripts" / "dev-mcp-tools.json")
        shutil.copy(ROOT / "scripts" / "dev-gateway-mcp-tools.json", self.root / "scripts" / "dev-gateway-mcp-tools.json")

    def check(self):
        return subprocess.run([sys.executable, "-I", str(CHECK), str(self.root)], capture_output=True, text=True, timeout=60)

    def test_the_repository_passes(self):
        result = subprocess.run([sys.executable, "-I", str(CHECK)], capture_output=True, text=True, timeout=60)
        self.assertEqual(0, result.returncode, result.stderr)

    def test_a_changed_golden_fails_until_the_list_is_made_again(self):
        self.assertEqual(0, self.check().returncode)
        golden = self.root / "DbDataWorkspace/tests/DbDataWorkspace.Tests/golden/mcp-tools.txt"
        golden.write_text(golden.read_text(encoding="utf-8") + "project_rename  reads-definitions,writes-definitions\n", encoding="utf-8")
        result = self.check()
        self.assertEqual(1, result.returncode)
        self.assertIn("DbDataWorkspace/tests/DbDataWorkspace.Tests/golden/mcp-tools.txt changed since scripts/dev-mcp-tools.json was made", result.stderr)
        self.assertIn("python3 -I scripts/dev-mcp.py --write-tools", result.stderr)

    def test_an_operation_that_left_its_golden_fails(self):
        listing = json.loads((self.root / "scripts" / "dev-mcp-tools.json").read_text(encoding="utf-8"))
        listing["tools"].append({"route": "console", "service": "workspace", "operation": "project_rename",
                                 "tool": {"name": "project_rename_on_workspace", "description": "d", "inputSchema": {"type": "object"}}})
        (self.root / "scripts" / "dev-mcp-tools.json").write_text(json.dumps(listing), encoding="utf-8")
        result = self.check()
        self.assertEqual(1, result.returncode)
        self.assertIn("'project_rename' is not a line of DbDataWorkspace/tests/DbDataWorkspace.Tests/golden/mcp-tools.txt", result.stderr)


if __name__ == "__main__":
    unittest.main()
