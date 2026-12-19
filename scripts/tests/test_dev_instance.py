"""scripts/dev-instance.sh, run in a small copy of the repository's layout with fake builds and fake servers: prepare runs each step once, then only
when an input changed; start, stop, status and restart run the four services as processes, joined to the console the way an install joins them."""
import os
import re
import shutil
import signal
import stat
import subprocess
import tempfile
import time
import unittest
from pathlib import Path

from gitenv import clean_env, run_git

ROOT = Path(__file__).resolve().parents[2]
SCRIPT = ROOT / "scripts" / "dev-instance.sh"

# The administrator's connection the tests give the script: a PostgreSQL that the fake psql stands for.
ADMIN = "Host=db.test;Port=5999;Username=admin;Password=admin-secret;Database=postgres"

SERVICES = {
    "console": ("DbDataKit/src/DbDataKit.Server", "dbdatakit-console"),
    "workspace": ("DbDataWorkspace/src/DbDataWorkspace.Server", "dbdatakit-workspace"),
    "runner": ("DbDataRunner/src/DbDataRunner.Server", "dbdatakit-runner"),
    "gateway": ("DbDataGateway/src/DbDataGateway.Server", "dbdatakit-gateway"),
}

# Each fake writes one line to the log and makes the output the real tool would.
FAKE_SLOT = """#!/usr/bin/env bash
echo "slot pool=${DBDATAKIT_BUILD_POOL:-} $(basename "$1")" >> "$FAKE_LOG"
exec "$@"
"""
FAKE_WEB_INSTALL = """#!/usr/bin/env bash
set -e
echo "web-install" >> "$FAKE_LOG"
mkdir -p "$(dirname "$0")/../Shared/web/node_modules"
"""
FAKE_FETCH_DUCKDB = """#!/usr/bin/env bash
set -e
echo "fetch-duckdb" >> "$FAKE_LOG"
mkdir -p "$(dirname "$0")/../.duckdb/linux-x64"
"""
FAKE_NPM = """#!/usr/bin/env bash
set -e
echo "npm $* in $(basename "$PWD")" >> "$FAKE_LOG"
[ -n "${FAKE_FAIL_NPM:-}" ] && exit 3
mkdir -p console/dist && echo built > console/dist/index.html
"""
# The development MCP forwarder's --console-token: records the call in a log of its own, and fails when FAKE_FAIL_MCP is set.
FAKE_DEV_MCP = """import os, sys
with open(os.environ["FAKE_LOG"] + ".mcp", "a") as log:
    log.write(" ".join(sys.argv[1:]) + "\\n")
if os.environ.get("FAKE_FAIL_MCP"):
    print("dev-mcp: the console registered no MCP client", file=sys.stderr)
    sys.exit(1)
"""
# The development Gateway MCP proxy's --end-user-token: records its arguments in a log of its own, and fails when FAKE_FAIL_GATEWAY_MCP is set.
FAKE_DEV_GATEWAY_MCP = """import os, sys
with open(os.environ["FAKE_LOG"] + ".gateway-mcp", "a") as log:
    log.write(" ".join(sys.argv[1:]) + "\\n")
if os.environ.get("FAKE_FAIL_GATEWAY_MCP"):
    print("dev-gateway-mcp: `identity service-account-list` of the Gateway failed (1): no state", file=sys.stderr)
    sys.exit(1)
"""
# psql: records the libpq variables it was given and the SQL on its standard input in a log of its own; fails like a server that does not answer
# when FAKE_FAIL_PSQL is set.
FAKE_PSQL = """#!/usr/bin/env bash
db=""
prev=""
for a in "$@"; do
  [ "$prev" = -d ] && db="$a"
  prev="$a"
done
{ echo "psql db=$db host=${PGHOST:-} port=${PGPORT:-} user=${PGUSER:-} password=${PGPASSWORD:-}"; cat; } >> "$FAKE_LOG.psql"
if [ -n "${FAKE_FAIL_PSQL:-}" ]; then
  echo 'psql: error: connection to server at "db.test" (10.0.0.9), port 5999 failed: Connection refused' >&2
  exit 2
fi
"""
FAKE_DOTNET = """#!/usr/bin/env bash
set -e
project="$2"
name="$(sed -n 's:.*<AssemblyName>\\(.*\\)</AssemblyName>.*:\\1:p' "$project")"
echo "dotnet $1 $name $* reuse=${MSBUILDDISABLENODEREUSE:-} skipjdbc=${DBDATAKIT_TEST_SKIP_JDBC:-}" >> "$FAKE_LOG"
mkdir -p "$(dirname "$project")/bin/Debug/net10.0"
echo built > "$(dirname "$project")/bin/Debug/net10.0/$name.dll"
"""


def write(path: Path, text: str, executable: bool = False) -> None:
    path.parent.mkdir(parents=True, exist_ok=True)
    path.write_text(text, encoding="utf-8")
    if executable:
        path.chmod(path.stat().st_mode | stat.S_IXUSR | stat.S_IXGRP | stat.S_IXOTH)


class Checkout(unittest.TestCase):
    """A small copy of the repository's layout with the script, fake tools and a git repository."""

    FAKE_DOTNET = FAKE_DOTNET

    def setUp(self):
        self.work = Path(tempfile.mkdtemp())
        self.addCleanup(shutil.rmtree, self.work, True)
        self.repo = self.work / "repo"
        self.log = self.work / "log"
        bin_dir = self.work / "bin"
        write(self.repo / "scripts" / "dev-instance.sh", SCRIPT.read_text(encoding="utf-8"), executable=True)
        write(self.repo / "scripts" / "build-slot.sh", FAKE_SLOT, executable=True)
        write(self.repo / "scripts" / "web-install.sh", FAKE_WEB_INSTALL, executable=True)
        write(self.repo / "scripts" / "fetch-duckdb.sh", FAKE_FETCH_DUCKDB, executable=True)
        write(self.repo / "scripts" / "dev-mcp.py", FAKE_DEV_MCP)
        write(self.repo / "scripts" / "dev-gateway-mcp.py", FAKE_DEV_GATEWAY_MCP)
        write(bin_dir / "npm", FAKE_NPM, executable=True)
        write(bin_dir / "dotnet", self.FAKE_DOTNET, executable=True)
        write(bin_dir / "psql", FAKE_PSQL, executable=True)
        write(self.repo / ".gitignore", "bin/\nobj/\nnode_modules/\ndist/\n.dev/\n.duckdb/\n")
        for name in ("Directory.Build.props", "Directory.Packages.props", "global.json", "chromium.pin", "duckdb.pin"):
            write(self.repo / name, name + "\n")
        write(self.repo / "Shared" / "web" / "package.json", "{}\n")
        write(self.repo / "Shared" / "web" / "package-lock.json", "{}\n")
        write(self.repo / "Shared" / "web" / "console" / "package.json", "{}\n")
        write(self.repo / "Shared" / "web" / "console" / "src" / "main.ts", "export {}\n")
        write(self.repo / "Shared" / "src" / "DbDataKit.Web" / "Web.cs", "class Web {}\n")
        for project, assembly in SERVICES.values():
            product = project.split("/")[0]
            write(self.repo / product / "Directory.Build.props", "<Project />\n")
            write(self.repo / project / (Path(project).name + ".csproj"), f"<Project><AssemblyName>{assembly}</AssemblyName></Project>\n")
            write(self.repo / project / "Program.cs", "class Program {}\n")
        run_git(self.repo, "init", "-q")
        run_git(self.repo, "add", "-A")
        self.env = clean_env({"PATH": f"{bin_dir}{os.pathsep}{os.environ['PATH']}", "FAKE_LOG": str(self.log), "HOME": str(self.work / "home"),
                              "DBDATAKIT_TEST_POSTGRES": ADMIN})
        # neither the machine's cloud session nor its state variables reach the script under test
        for name in ("CLAUDE_CODE_REMOTE", "XDG_CONFIG_HOME", "DBDATAKIT_DEV_STATE_PASSWORD", "DBDATAKIT_STATE_ENGINE", "DBDATAKIT_STATE_CONNECTION"):
            self.env.pop(name, None)


@unittest.skipUnless(shutil.which("bash") and shutil.which("git") and shutil.which("flock"), "bash, git and flock are needed")
class Prepare(Checkout):
    def prepare(self, *args, env=None):
        """Runs prepare; the result and the steps it ran (the lines of the fake log), and empties the log."""
        result = subprocess.run(["bash", str(self.repo / "scripts" / "dev-instance.sh"), "prepare", *args], capture_output=True, text=True,
                                env=env or self.env, timeout=120)
        ran = self.log.read_text(encoding="utf-8").splitlines() if self.log.exists() else []
        self.log.unlink(missing_ok=True)
        return result, ran

    def built(self, ran):
        return sorted(line.split()[2] for line in ran if line.startswith("dotnet "))

    def touch(self, rel):
        path = self.repo / rel
        time.sleep(0.01)
        os.utime(path, None)

    def test_the_first_prepare_runs_every_step_through_a_build_slot_and_the_second_runs_nothing(self):
        result, ran = self.prepare()
        self.assertEqual(0, result.returncode, result.stderr)
        self.assertIn("web-install", ran)
        self.assertTrue(any(line.startswith("npm run build -w @dbdatakit/console in web") for line in ran), ran)
        self.assertEqual(["dbdatakit-console", "dbdatakit-gateway", "dbdatakit-runner", "dbdatakit-workspace"], self.built(ran))
        self.assertLess(ran.index("fetch-duckdb"), next(i for i, line in enumerate(ran) if line.startswith("dotnet build dbdatakit-gateway")))
        slots = [line for line in ran if line.startswith("slot ")]
        self.assertEqual(["slot pool=node web-install.sh", "slot pool=node npm"] + ["slot pool= dotnet"] * 4, slots)
        for line in ran:
            if line.startswith("dotnet "):
                self.assertIn("-p:UseSharedCompilation=false", line)
                self.assertIn("reuse=1 skipjdbc=true", line)

        result, ran = self.prepare()
        self.assertEqual(0, result.returncode, result.stderr)
        self.assertEqual([], ran)
        self.assertEqual("", result.stdout + result.stderr, "a prepare with nothing to do prints nothing")

    def test_a_changed_shared_library_rebuilds_the_four_services_and_not_the_web_app(self):
        self.prepare()
        self.touch("Shared/src/DbDataKit.Web/Web.cs")
        _, ran = self.prepare()
        self.assertEqual(["dbdatakit-console", "dbdatakit-gateway", "dbdatakit-runner", "dbdatakit-workspace"], self.built(ran))
        self.assertNotIn("web-install", ran)
        self.assertFalse(any(line.startswith("npm") for line in ran), ran)

    def test_a_changed_duckdb_pin_fetches_the_engine_and_rebuilds_every_service(self):
        """duckdb.pin is one of the root pins libraries embed, so the four builds see it too."""
        self.prepare()
        self.touch("duckdb.pin")
        _, ran = self.prepare()
        self.assertIn("fetch-duckdb", ran)
        self.assertEqual(["dbdatakit-console", "dbdatakit-gateway", "dbdatakit-runner", "dbdatakit-workspace"], self.built(ran))
        _, ran = self.prepare("workspace")
        self.assertEqual([], ran)

    def test_a_changed_product_file_rebuilds_that_service_only(self):
        self.prepare()
        self.touch("DbDataRunner/src/DbDataRunner.Server/Program.cs")
        _, ran = self.prepare()
        self.assertEqual(["dbdatakit-runner"], self.built(ran))
        self.touch("DbDataGateway/Directory.Build.props")
        _, ran = self.prepare()
        self.assertEqual(["dbdatakit-gateway"], self.built(ran))

    def test_a_changed_web_source_rebuilds_the_web_app_and_a_changed_lock_file_installs_again(self):
        self.prepare()
        self.touch("Shared/web/console/src/main.ts")
        _, ran = self.prepare()
        self.assertEqual(1, len([line for line in ran if line.startswith("npm ")]), ran)
        self.assertNotIn("web-install", ran)
        self.assertEqual([], self.built(ran))
        self.touch("Shared/web/package-lock.json")
        _, ran = self.prepare()
        self.assertIn("web-install", ran)
        self.assertEqual(1, len([line for line in ran if line.startswith("npm ")]), ran)

    def test_a_deleted_or_added_input_runs_the_step_again(self):
        self.prepare()
        (self.repo / "DbDataWorkspace/src/DbDataWorkspace.Server/Program.cs").unlink()
        _, ran = self.prepare()
        self.assertEqual(["dbdatakit-workspace"], self.built(ran))
        write(self.repo / "DbDataWorkspace/src/DbDataWorkspace.Server/New.cs", "class New {}\n")
        _, ran = self.prepare()
        self.assertEqual(["dbdatakit-workspace"], self.built(ran))

    def test_outputs_and_ignored_files_are_not_inputs(self):
        self.prepare()
        write(self.repo / "DbDataKit/src/DbDataKit.Server/obj/generated.cs", "x\n")
        write(self.repo / "Shared/web/node_modules/.tmp/app.tsbuildinfo", "x\n")
        _, ran = self.prepare()
        self.assertEqual([], ran)

    def test_a_missing_output_builds_again(self):
        self.prepare()
        shutil.rmtree(self.repo / "DbDataKit/src/DbDataKit.Server/bin")
        shutil.rmtree(self.repo / "Shared/web/console/dist")
        _, ran = self.prepare()
        self.assertEqual(["dbdatakit-console"], self.built(ran))
        self.assertEqual(1, len([line for line in ran if line.startswith("npm ")]), ran)
        self.assertNotIn("web-install", ran)

    def test_named_services_build_only_those_and_the_console_brings_its_web_app(self):
        _, ran = self.prepare("workspace")
        self.assertEqual(["fetch-duckdb", "slot pool= dotnet", "dotnet build dbdatakit-workspace"], [" ".join(line.split()[:3]) for line in ran],
                         "the Workspace's build copies the DuckDB engine too")
        _, ran = self.prepare("console")
        self.assertIn("web-install", ran)
        self.assertEqual(["dbdatakit-console"], self.built(ran))

    def test_a_failed_step_ends_its_service_the_others_build_and_it_runs_again_next_time(self):
        result, ran = self.prepare(env={**self.env, "FAKE_FAIL_NPM": "1"})
        self.assertEqual(1, result.returncode)
        self.assertIn("web-console failed (exit 3)", result.stderr)
        self.assertIn("prepare failed for: console", result.stderr)
        self.assertEqual(["dbdatakit-gateway", "dbdatakit-runner", "dbdatakit-workspace"], self.built(ran), "the console's server is not built after its web app failed")
        _, ran = self.prepare()
        self.assertEqual(1, len([line for line in ran if line.startswith("npm ")]), ran)
        self.assertNotIn("web-install", ran)
        self.assertEqual(["dbdatakit-console"], self.built(ran))

    def test_an_unknown_service_or_command_prints_the_usage(self):
        for args in (["prepare", "store"], ["build"], []):
            with self.subTest(args):
                result = subprocess.run(["bash", str(self.repo / "scripts" / "dev-instance.sh"), *args], capture_output=True, text=True, env=self.env)
                self.assertEqual(2, result.returncode)
                self.assertIn("usage: scripts/dev-instance.sh prepare", result.stderr)


# The servers' fake: `dotnet <program>.dll server run|health check|setup invite|pair`, as the real programs answer them, and `dotnet build` as above.
FAKE_SERVERS = r'''#!/usr/bin/env bash
set -e
if [ "$1" = build ]; then
  project="$2"
  name="$(sed -n 's:.*<AssemblyName>\(.*\)</AssemblyName>.*:\1:p' "$project")"
  echo "dotnet build $name" >> "$FAKE_LOG"
  mkdir -p "$(dirname "$project")/bin/Debug/net10.0"
  echo built > "$(dirname "$project")/bin/Debug/net10.0/$name.dll"
  exit 0
fi
program="$(basename "$1" .dll)"
shift
repo=""
prev=""
for a in "$@"; do
  [ "$prev" = --repo ] && repo="$a"
  prev="$a"
done
case "$program" in
  dbdatakit-console) settings="$repo/settings.yaml"; port=7800 ;;
  dbdatakit-gateway) settings="$repo/config/server.yaml"; port=7821 ;;
  dbdatakit-runner) settings="$repo/server.yaml"; port=7840 ;;
  dbdatakit-workspace) settings="$repo/server.yaml"; port=7860 ;;
esac
case "$1 $2" in
  "state init")
    echo "state-init $program $* password=${DBDATAKIT_DEV_STATE_PASSWORD:-}" >> "$FAKE_LOG"
    echo "state-admin $program ${DBDATAKIT_DEV_STATE_ADMIN:-}" >> "$FAKE_LOG"
    [ "${FAKE_FAIL_STATE_INIT:-}" = "$program" ] && { echo "FAILED  current     The state this server has now (1 module(s) registered in $repo/state.db) already holds data" >&2; exit 19; }
    mkdir -p "$(dirname "$settings")"
    printf 'state:\n  engine: postgres\n' >> "$settings"
    ;;
  "server run")
    echo "run $program $*" >> "$FAKE_LOG"
    echo "password $program ${DBDATAKIT_DEV_STATE_PASSWORD:-}" >> "$FAKE_LOG"
    if [ "${FAKE_FAIL_START:-}" = "$program" ]; then
      mkdir -p "$repo/../logs/$program"
      echo "The start failed at the ports step: port $port is held by another program." > "$repo/../logs/$program/startup-failure-$program.txt"
      echo "failed" >&2
      exit 1
    fi
    [ "$program" = dbdatakit-console ] && [ ! -f "$repo/tls.pfx" ] && head -c 32 /dev/urandom > "$repo/tls.pfx"
    mkdir -p "$(dirname "$settings")"
    # in development mode the Gateway writes the development administrator's personal access token to its data folder
    if [ "$program" = dbdatakit-gateway ] && [ "${*: -1}" = --development ]; then printf 'ddk_fake_%s' "$RANDOM" > "$repo/development-token"; fi
    # the address a first start pins, written as each server writes it
    if ! grep -qE '^(listen|public):' "$settings" 2>/dev/null; then
      case "$program" in
        dbdatakit-console) echo "listen: [https://localhost:$port]" >> "$settings" ;;
        dbdatakit-gateway) printf 'public:\n  listen: "https://0.0.0.0:7820"\nflightsql:\n  listen: "https://0.0.0.0:%s"\nmanagement:\n  listen: "https://127.0.0.1:7822"\n' "$port" >> "$settings" ;;
        *) echo "listen: https://127.0.0.1:$port" >> "$settings" ;;
      esac
    fi
    # the join is the last step of a start: the server answers its health check a moment before it has joined
    if [ -f "$repo/join-request.yaml" ]; then
      sleep 0.7
      echo "joined $program $(sed -n 's/^token: //p' "$repo/join-request.yaml")" >> "$FAKE_LOG"
      rm "$repo/join-request.yaml"
    fi
    trap 'exit 0' TERM
    while :; do sleep 0.1; done
    ;;
  "health check")
    grep -qE '^(listen|flightsql):' "$settings"
    ;;
  "setup invite")
    echo "invite $3" >> "$FAKE_LOG"
    [ -f "$repo/tls.pfx" ] || { echo "The console in $repo has no certificate yet." >&2; exit 1; }
    echo "Run this on the $3's machine, as an administrator, before 2026-11-28 10:00:00Z. It works once:"
    echo "    dbdatakit-$3 pair --host https://localhost:7800 --token - --console-thumbprint sha256:0123"
    echo "It asks for the token; type or paste: token-for-$3"
    echo "The command names https://localhost:7800, which only a server on this machine reaches."
    ;;
  "pair --host")
    echo "pair $program $*" >> "$FAKE_LOG"
    mkdir -p "$repo"
    [ "$5" = - ] || { echo "pair reads the token on standard input: give --token -" >&2; exit 2; }
    read -r token
    printf 'schema: join-request/1\ntoken: %s\n' "$token" > "$repo/join-request.yaml"
    echo "No $program service is registered on this machine. Start the server to join: $program server run --repo $repo"
    ;;
  *) echo "fake dotnet: $program $*" >&2; exit 64 ;;
esac
'''


@unittest.skipUnless(shutil.which("bash") and shutil.which("git") and shutil.which("flock") and shutil.which("setsid"), "bash, git, flock and setsid are needed")
class Lifecycle(Checkout):
    """start, stop, status and restart, with fake servers that join, answer their health check and run until they are stopped."""

    FAKE_DOTNET = FAKE_SERVERS

    def setUp(self):
        super().setUp()
        self.addCleanup(self.kill_all)

    def kill_all(self):
        for pid_file in (self.repo / ".dev" / "run").glob("*.pid"):
            try:
                os.killpg(int(pid_file.read_text()), signal.SIGKILL)
            except (ProcessLookupError, ValueError):
                pass

    def run_script(self, *args, env=None):
        """Runs the script; the result and the fake log's lines, and empties the log."""
        result = subprocess.run(["bash", str(self.repo / "scripts" / "dev-instance.sh"), *args], capture_output=True, text=True,
                                env=env or self.env, timeout=120)
        ran = self.log.read_text(encoding="utf-8").splitlines() if self.log.exists() else []
        self.log.unlink(missing_ok=True)
        return result, ran

    def pids(self):
        return {p.stem: int(p.read_text()) for p in (self.repo / ".dev" / "run").glob("*.pid")}

    @staticmethod
    def alive(pid):
        try:
            os.kill(pid, 0)
            return True
        except ProcessLookupError:
            return False

    def test_start_runs_the_four_joins_the_three_to_the_console_and_a_second_start_does_nothing(self):
        result, ran = self.run_script("start")
        self.assertEqual(0, result.returncode, result.stderr)
        runs = [line.split()[1] for line in ran if line.startswith("run ")]
        self.assertEqual(["dbdatakit-console", "dbdatakit-gateway", "dbdatakit-runner", "dbdatakit-workspace"], runs, "the console first, then the start order")
        self.assertEqual(["invite gateway", "invite runner", "invite workspace"], [line for line in ran if line.startswith("invite ")])
        self.assertEqual(["joined dbdatakit-gateway token-for-gateway", "joined dbdatakit-runner token-for-runner", "joined dbdatakit-workspace token-for-workspace"],
                         [line for line in ran if line.startswith("joined ")])
        pairs = [line for line in ran if line.startswith("pair ")]
        self.assertEqual(["dbdatakit-gateway", "dbdatakit-runner", "dbdatakit-workspace"], [line.split()[1] for line in pairs])
        for line in pairs:
            with self.subTest(line):
                self.assertTrue(line.endswith(" --no-restart"), "pair restarts no installed service of the same program")
                self.assertIn(" --token - ", line, "the token is piped in, never an argument")
        for line in ran:
            if line.startswith("run "):
                with self.subTest(line):
                    folder = {"dbdatakit-console": "server", "dbdatakit-gateway": "gateway", "dbdatakit-runner": "runner", "dbdatakit-workspace": "workspace"}[line.split()[1]]
                    self.assertIn(f"server run --repo {self.repo / '.dev' / folder}", line, "every server run takes its folder as --repo")
                    self.assertEqual(line.startswith("run dbdatakit-console "), "--web-root" in line, "the console serves the web app prepare built")
        self.assertIn("console is on https://localhost:7800", result.stdout)
        self.assertEqual(4, len([p for p in self.pids().values() if self.alive(p)]))

        status, _ = self.run_script("status")
        self.assertEqual(0, status.returncode)
        self.assertRegex(status.stdout, r"workspace\s+running, process \d+, https://127.0.0.1:7860\n")
        self.assertRegex(status.stdout, r"console\s+running, process \d+, https://localhost:7800\n", "the first address of a list")
        self.assertRegex(status.stdout, r"gateway\s+running, process \d+, https://0.0.0.0:7820\n", "the Gateway's public listener, unquoted")

        pids = self.pids()
        result, ran = self.run_script("start")
        self.assertEqual(0, result.returncode, result.stderr)
        self.assertEqual("", result.stdout + result.stderr, "a start with nothing to do prints nothing")
        self.assertEqual([], ran)
        self.assertEqual(pids, self.pids())

    def test_every_service_runs_in_development_mode_and_the_gateway_token_is_copied_for_the_agent(self):
        result, ran = self.run_script("start")
        self.assertEqual(0, result.returncode, result.stderr)
        runs = [line for line in ran if line.startswith("run ")]
        self.assertEqual(4, len(runs))
        for line in runs:
            with self.subTest(line):
                self.assertTrue(line.endswith(" --development"), line)
        token = self.repo / ".dev" / "token"
        self.assertEqual((self.repo / ".dev" / "gateway" / "development-token").read_text(), token.read_text())
        self.assertEqual(0o600, token.stat().st_mode & 0o777, "only its owner reads the token")

        # a restart of the Gateway copies the token it wrote at that start
        result, _ = self.run_script("restart", "gateway")
        self.assertEqual(0, result.returncode, result.stderr)
        self.assertEqual((self.repo / ".dev" / "gateway" / "development-token").read_text(), token.read_text())

    def test_start_prints_the_console_port_for_the_preview(self):
        result, ran = self.run_script("start")
        self.assertEqual(0, result.returncode, result.stderr)
        self.assertIn("dev-instance: preview: port 7800 (the console, https://localhost:7800)\n", result.stdout)
        run = next(line for line in ran if line.startswith("run dbdatakit-console "))
        self.assertNotIn("--public-url", run, "unset, the public address is the address the console listens on")
        self.run_script("stop", "console")
        result, ran = self.run_script("start", "console")
        self.assertIn("dev-instance: preview: port 7800", result.stdout, "each start of the console prints it")

    def test_the_public_address_is_the_one_the_preview_opens_and_a_change_names_the_restart(self):
        preview = "https://7800-preview.example"
        result, ran = self.run_script("start", "console", env={**self.env, "DBDATAKIT_DEV_PUBLIC_URL": preview})
        self.assertEqual(0, result.returncode, result.stderr)
        run = next(line for line in ran if line.startswith("run dbdatakit-console "))
        self.assertIn(f" --public-url {preview} ", run)
        self.assertIn(f"dev-instance: preview: port 7800 (the console, https://localhost:7800; its public address is {preview})", result.stdout)

        result, ran = self.run_script("start", "console", env={**self.env, "DBDATAKIT_DEV_PUBLIC_URL": preview})
        self.assertEqual("", result.stdout + result.stderr, "the same address: nothing to do")
        result, ran = self.run_script("start", "console")
        self.assertIn("the console runs with another public address than DBDATAKIT_DEV_PUBLIC_URL (none); scripts/dev-instance.sh restart console applies it",
                      result.stdout)
        self.assertEqual([], [line for line in ran if line.startswith("run ")], "the running console is left as it is")
        result, ran = self.run_script("restart", "console")
        self.assertEqual(0, result.returncode, result.stderr)
        self.assertNotIn("--public-url", next(line for line in ran if line.startswith("run dbdatakit-console ")))

    def mcp_calls(self):
        path = Path(str(self.log) + ".mcp")
        calls = path.read_text(encoding="utf-8").splitlines() if path.exists() else []
        path.unlink(missing_ok=True)
        return calls

    def test_each_start_with_the_console_running_makes_sure_of_the_forwarders_console_token(self):
        result, _ = self.run_script("start")
        self.assertEqual(0, result.returncode, result.stderr)
        self.assertEqual(["--console-token"], self.mcp_calls())
        result, _ = self.run_script("start")
        self.assertEqual("", result.stdout + result.stderr, "with the token current it prints nothing")
        self.assertEqual(["--console-token"], self.mcp_calls())
        self.run_script("stop", "console")
        self.run_script("start", "workspace")
        self.assertEqual([], self.mcp_calls(), "no console runs: there is nothing to make the token with")

    def gateway_mcp_calls(self):
        path = Path(str(self.log) + ".gateway-mcp")
        calls = path.read_text(encoding="utf-8").splitlines() if path.exists() else []
        path.unlink(missing_ok=True)
        return calls

    def test_each_start_with_the_gateway_running_makes_sure_of_the_proxys_end_user_token(self):
        result, _ = self.run_script("start")
        self.assertEqual(0, result.returncode, result.stderr)
        dll = self.repo / "DbDataGateway/src/DbDataGateway.Server/bin/Debug/net10.0/dbdatakit-gateway.dll"
        self.assertEqual([f"--end-user-token dotnet {dll}"], self.gateway_mcp_calls(), "the proxy runs the Gateway's own command line")
        result, _ = self.run_script("start")
        self.assertEqual("", result.stdout + result.stderr, "with the token current it prints nothing")
        self.assertEqual(1, len(self.gateway_mcp_calls()))
        self.run_script("stop", "gateway")
        self.run_script("start", "workspace")
        self.assertEqual([], self.gateway_mcp_calls(), "no Gateway runs: there is nothing to make the token with")

    def test_an_end_user_token_that_cannot_be_made_is_said_and_the_instance_still_runs(self):
        result, _ = self.run_script("start", env={**self.env, "FAKE_FAIL_GATEWAY_MCP": "1"})
        self.assertEqual(0, result.returncode, result.stderr)
        self.assertIn("the development Gateway MCP proxy has no end user's token:", result.stderr)
        self.assertIn("`identity service-account-list` of the Gateway failed", result.stderr)
        self.assertEqual(4, len([p for p in self.pids().values() if self.alive(p)]))

    def test_a_token_that_cannot_be_made_is_said_and_the_instance_still_runs(self):
        result, _ = self.run_script("start", env={**self.env, "FAKE_FAIL_MCP": "1"})
        self.assertEqual(0, result.returncode, result.stderr)
        self.assertIn("the development MCP forwarder has no token for the console:", result.stderr)
        self.assertIn("dev-mcp: the console registered no MCP client", result.stderr)
        self.assertEqual(4, len([p for p in self.pids().values() if self.alive(p)]))

    def test_stop_leaves_no_process_and_a_new_start_does_not_join_again(self):
        self.run_script("start")
        pids = self.pids()
        result, _ = self.run_script("stop")
        self.assertEqual(0, result.returncode, result.stderr)
        self.assertEqual([], [s for s, p in pids.items() if self.alive(p)])
        self.assertEqual({}, self.pids())
        status, _ = self.run_script("status")
        self.assertEqual(1, status.returncode)
        self.assertEqual(4, status.stdout.count("stopped"))
        result, _ = self.run_script("stop")
        self.assertEqual("", result.stdout + result.stderr, "a stop with nothing to do prints nothing")

        result, ran = self.run_script("start")
        self.assertEqual(0, result.returncode, result.stderr)
        self.assertEqual(4, len([line for line in ran if line.startswith("run ")]))
        self.assertEqual([], [line for line in ran if line.startswith(("invite ", "pair ", "joined "))])

    def test_a_service_that_has_not_joined_brings_the_console(self):
        result, ran = self.run_script("start", "workspace")
        self.assertEqual(0, result.returncode, result.stderr)
        self.assertEqual(["dbdatakit-console", "dbdatakit-workspace"], [line.split()[1] for line in ran if line.startswith("run ")])
        self.assertEqual(["dbdatakit-console", "dbdatakit-workspace"], self.built(ran))
        self.run_script("stop", "console")
        result, ran = self.run_script("start", "workspace")
        self.assertEqual("", result.stdout + result.stderr, "the Workspace runs, joined")
        self.run_script("stop", "workspace")
        result, ran = self.run_script("start", "workspace")
        self.assertEqual(["dbdatakit-workspace"], [line.split()[1] for line in ran if line.startswith("run ")], "a joined service starts without the console")

    def built(self, ran):
        return sorted(line.split()[2] for line in ran if line.startswith("dotnet build "))

    def test_a_failed_start_prints_the_startup_failure_file_and_the_others_start(self):
        result, ran = self.run_script("start", env={**self.env, "FAKE_FAIL_START": "dbdatakit-runner"})
        self.assertEqual(1, result.returncode)
        self.assertIn("runner did not start", result.stderr)
        self.assertIn("startup-failure-dbdatakit-runner.txt", result.stderr)
        self.assertIn("The start failed at the ports step: port 7840 is held by another program.", result.stderr)
        self.assertIn("start failed for: runner", result.stderr)
        self.assertEqual(["dbdatakit-console", "dbdatakit-gateway", "dbdatakit-runner", "dbdatakit-workspace"], [line.split()[1] for line in ran if line.startswith("run ")])
        status, _ = self.run_script("status")
        self.assertRegex(status.stdout, r"runner\s+stopped")
        self.assertRegex(status.stdout, r"workspace\s+running")

        result, ran = self.run_script("start")
        self.assertEqual(0, result.returncode, result.stderr)
        self.assertEqual(["dbdatakit-runner"], [line.split()[1] for line in ran if line.startswith("run ")])
        self.assertEqual(["invite runner"], [line for line in ran if line.startswith("invite ")], "the runner's join request was not used: a new token")

    def test_a_console_that_fails_starts_nothing_else(self):
        result, ran = self.run_script("start", env={**self.env, "FAKE_FAIL_START": "dbdatakit-console"})
        self.assertEqual(1, result.returncode)
        self.assertIn("startup-failure-dbdatakit-console.txt", result.stderr)
        self.assertEqual(["dbdatakit-console"], [line.split()[1] for line in ran if line.startswith("run ")])

    def test_restart_rebuilds_and_restarts_that_service_alone(self):
        self.run_script("start")
        pids = self.pids()
        time.sleep(0.01)
        os.utime(self.repo / "DbDataWorkspace/src/DbDataWorkspace.Server/Program.cs", None)
        result, ran = self.run_script("restart", "workspace")
        self.assertEqual(0, result.returncode, result.stderr)
        self.assertEqual(["dbdatakit-workspace"], self.built(ran))
        self.assertEqual(["dbdatakit-workspace"], [line.split()[1] for line in ran if line.startswith("run ")])
        self.assertFalse(self.alive(pids["workspace"]))
        after = self.pids()
        self.assertNotEqual(pids["workspace"], after["workspace"])
        self.assertEqual({s: p for s, p in pids.items() if s != "workspace"}, {s: p for s, p in after.items() if s != "workspace"})

    def test_a_running_service_with_a_newer_build_is_named(self):
        self.run_script("start")
        time.sleep(0.01)
        os.utime(self.repo / "DbDataRunner/src/DbDataRunner.Server/bin/Debug/net10.0/dbdatakit-runner.dll", (time.time() + 5, time.time() + 5))
        result, ran = self.run_script("start")
        self.assertEqual(0, result.returncode, result.stderr)
        self.assertIn("runner runs an older build than the one prepared; scripts/dev-instance.sh restart runner serves the new one", result.stdout)
        self.assertEqual([], [line for line in ran if line.startswith("run ")])

    def test_a_new_console_folder_joins_the_services_again(self):
        self.run_script("start")
        self.run_script("stop")
        shutil.rmtree(self.repo / ".dev" / "server")
        result, ran = self.run_script("start")
        self.assertEqual(0, result.returncode, result.stderr)
        self.assertEqual(["invite gateway", "invite runner", "invite workspace"], [line for line in ran if line.startswith("invite ")])

    def psql_calls(self):
        path = Path(str(self.log) + ".psql")
        text = path.read_text(encoding="utf-8") if path.exists() else ""
        path.unlink(missing_ok=True)
        return text

    def database(self):
        return "dbdatakit_dev_" + subprocess.run(["cksum"], input=str(self.repo), capture_output=True, text=True).stdout.split()[0]

    def test_each_service_keeps_its_state_in_postgresql_with_a_login_of_its_own(self):
        result, ran = self.run_script("start")
        self.assertEqual(0, result.returncode, result.stderr)
        database = self.database()
        password = (self.repo / ".dev" / "state" / "password").read_text()
        self.assertRegex(password, r"^[0-9a-f]{32}$")
        self.assertEqual(0o600, (self.repo / ".dev" / "state" / "password").stat().st_mode & 0o777, "only its owner reads the password")

        sql = self.psql_calls()
        self.assertIn("host=db.test port=5999 user=admin password=admin-secret", sql, "psql signs in with the administrator's connection")
        self.assertIn(f"SELECT 'CREATE DATABASE {database}' WHERE NOT EXISTS", sql)
        inits = {line.split()[1]: line for line in ran if line.startswith("state-init ")}
        self.assertEqual({"dbdatakit-console", "dbdatakit-gateway", "dbdatakit-runner", "dbdatakit-workspace"}, set(inits))
        for service, (_, program) in SERVICES.items():
            with self.subTest(service):
                login = f"{database}_{service}"
                self.assertIn(f"ALTER ROLE {login} LOGIN PASSWORD '{password}';", sql)
                self.assertIn(f"GRANT CONNECT ON DATABASE {database} TO {login};", sql)
                folder = {"console": "server"}.get(service, service)
                self.assertIn(f"state init --topology install --engine postgres --connection Host=db.test;Port=5999;Database={database};Username={login};"
                              f"Password=env:DBDATAKIT_DEV_STATE_PASSWORD --login {login} --admin-connection env:DBDATAKIT_DEV_STATE_ADMIN --apply "
                              f"--repo {self.repo / '.dev' / folder} password={password}", inits[program])
                self.assertIn(f"password {program} {password}", ran, "the service reads its login's password from DBDATAKIT_DEV_STATE_PASSWORD")
                self.assertNotIn("admin-secret", inits[program], "the administrator's password is never on a command line")
                self.assertIn(f"state-admin {program} Host=db.test;Port=5999;Username=admin;Password=admin-secret;Database={database}", ran,
                              "the administrator makes the schemas in this checkout's database, not in the one of DBDATAKIT_TEST_POSTGRES")
        for program in ("dbdatakit-gateway", "dbdatakit-runner", "dbdatakit-workspace"):
            with self.subTest(program):
                self.assertLess(ran.index(inits[program]), next(i for i, line in enumerate(ran) if line.startswith(f"pair {program} ")),
                                "the state is in place before the service pairs")
        self.assertIn(f"dev-instance: runner keeps its state in PostgreSQL: database {database}, login {database}_runner", result.stdout)

        self.run_script("stop")
        result, ran = self.run_script("start")
        self.assertEqual(0, result.returncode, result.stderr)
        self.assertEqual([], [line for line in ran if line.startswith("state-init ")], "the state is in place: no state init")
        self.assertNotIn("keeps its state", result.stdout)

    def test_a_newer_build_runs_state_init_again_and_a_new_folder_drops_the_old_schemas(self):
        self.run_script("start")
        self.psql_calls()
        time.sleep(0.01)
        os.utime(self.repo / "DbDataRunner/src/DbDataRunner.Server/Program.cs", None)
        result, ran = self.run_script("restart", "runner")
        self.assertEqual(0, result.returncode, result.stderr)
        self.assertEqual(["dbdatakit-runner"], [line.split()[1] for line in ran if line.startswith("state-init ")],
                         "the administrator applies the migrations of the runner's new build")
        self.assertNotIn("DROP SCHEMA", self.psql_calls())

        self.run_script("stop", "workspace")
        shutil.rmtree(self.repo / ".dev" / "workspace")
        result, ran = self.run_script("start", "workspace")
        self.assertEqual(0, result.returncode, result.stderr)
        sql = self.psql_calls()
        self.assertIn(f"psql db={self.database()} ", sql)
        self.assertIn("starts_with(nspname, 'dbdatakit_workspace_main_')", sql, "a new folder is a new Workspace: its old schemas go")
        self.assertEqual(["dbdatakit-workspace"], [line.split()[1] for line in ran if line.startswith("state-init ")])
        self.assertIn("dev-instance: workspace keeps its state in PostgreSQL", result.stdout)

    def test_with_no_postgresql_start_builds_and_starts_nothing_and_says_how_to_start_one(self):
        env = {k: v for k, v in self.env.items() if k != "DBDATAKIT_TEST_POSTGRES"}
        result, ran = self.run_script("start", env=env)
        self.assertEqual(1, result.returncode)
        self.assertIn("the development instance keeps its state in PostgreSQL, and DBDATAKIT_TEST_POSTGRES is not set. Nothing was started.", result.stderr)
        self.assertIn("testenv/testenv.sh up postgres, then eval \"$(testenv/testenv.sh env dbdatakit)\"", result.stderr)
        self.assertIn("CLAUDE_CODE_REMOTE=true DBDATAKIT_DEV_PREPARE_ON_START=0 scripts/session-start.sh", result.stderr)
        self.assertEqual([], ran, "nothing was built or started")

        result, ran = self.run_script("start", env={**self.env, "FAKE_FAIL_PSQL": "1"})
        self.assertEqual(1, result.returncode)
        self.assertIn("the PostgreSQL of DBDATAKIT_TEST_POSTGRES (db.test:5999) does not answer: psql: error: connection to server", result.stderr)
        self.assertNotIn("admin-secret", result.stdout + result.stderr)
        self.assertEqual([], ran)

    def test_in_a_cloud_session_without_the_variable_it_uses_the_session_start_hooks_postgresql(self):
        hook_password = self.work / "home" / ".config" / "dbdatakit" / "postgres-password"
        write(hook_password, "hook-secret")
        env = {k: v for k, v in self.env.items() if k != "DBDATAKIT_TEST_POSTGRES"}
        result, ran = self.run_script("start", "console", env={**env, "CLAUDE_CODE_REMOTE": "true"})
        self.assertEqual(0, result.returncode, result.stderr)
        self.assertIn("host=localhost port=5432 user=postgres password=hook-secret", self.psql_calls())
        init = next(line for line in ran if line.startswith("state-init "))
        self.assertIn("--connection Host=localhost;Port=5432;", init)

    def test_a_folder_with_state_from_before_says_to_delete_it(self):
        result, ran = self.run_script("start", env={**self.env, "FAKE_FAIL_STATE_INIT": "dbdatakit-console"})
        self.assertEqual(1, result.returncode)
        self.assertIn("console's state could not be put in PostgreSQL (state init):", result.stderr)
        self.assertIn(f"{self.repo / '.dev' / 'server'} holds a state from before (SQLite); delete that folder and run start again", result.stderr)
        self.assertEqual([], [line for line in ran if line.startswith("run ")])

    def test_an_unknown_service_or_a_restart_of_nothing_prints_the_usage(self):
        for args in (["start", "store"], ["stop", "build"], ["status", "x"], ["restart"], ["restart", "store"]):
            with self.subTest(args):
                result, ran = self.run_script(*args)
                self.assertEqual(2, result.returncode)
                self.assertIn("usage: scripts/dev-instance.sh", result.stderr)
                self.assertEqual([], ran)


class TheServicesMatchTheRepository(unittest.TestCase):
    """The script names each service's project, program and output folder; they must be the repository's."""

    def test_each_service_project_builds_the_program_the_script_expects(self):
        text = SCRIPT.read_text(encoding="utf-8")
        tfm = re.search(r"<TargetFramework>([^<]+)</TargetFramework>", (ROOT / "Directory.Build.props").read_text(encoding="utf-8")).group(1)
        self.assertIn(f"TFM={tfm}", text)
        for service, (project, assembly) in SERVICES.items():
            with self.subTest(service):
                product = project.split("/")[0]
                self.assertRegex(text, rf'{service}\)\s+echo "{re.escape(project)} {assembly} {product}"')
                csproj = ROOT / project / (Path(project).name + ".csproj")
                self.assertIn(f"<AssemblyName>{assembly}</AssemblyName>", csproj.read_text(encoding="utf-8"))

    def test_a_service_references_only_its_own_product_and_shared(self):
        """The inputs of a service's build are its product's src and Shared/src; a reference outside them would leave changes unseen."""
        for service, (project, _) in SERVICES.items():
            with self.subTest(service):
                product = project.split("/")[0]
                seen, todo = set(), [ROOT / project / (Path(project).name + ".csproj")]
                while todo:
                    path = todo.pop().resolve()
                    if path in seen:
                        continue
                    seen.add(path)
                    rel = path.relative_to(ROOT).as_posix()
                    self.assertTrue(rel.startswith((f"{product}/src/", "Shared/src/")), f"{service} references {rel}")
                    text = path.read_text(encoding="utf-8")
                    for include in re.findall(r'<ProjectReference[^>]*Include="([^"$]+)"', text):
                        todo.append(path.parent / include.replace("\\", "/"))
                    for name in re.findall(r'<DbDataKitReference[^>]*Include="([^"]+)"', text):
                        todo.append(ROOT / "Shared" / "src" / f"DbDataKit.{name}" / f"DbDataKit.{name}.csproj")
                    for name in re.findall(r'Include="\$\(DbDataKitRoot\)src[\\/](DbDataKit\.[^\\/"]+)[\\/]', text):
                        todo.append(ROOT / "Shared" / "src" / name / f"{name}.csproj")


if __name__ == "__main__":
    unittest.main()
