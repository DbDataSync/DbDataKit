"""scripts/session-start.sh, the SessionStart hook: it starts prepare in the background and returns at once, only in a cloud session, and never fails."""
import json
import os
import shutil
import stat
import subprocess
import tempfile
import time
import unittest
from pathlib import Path

ROOT = Path(__file__).resolve().parents[2]
SCRIPT = ROOT / "scripts" / "session-start.sh"

# A fake that is told to wait: it goes on when the file the variable names exists, so a test can see that the hook returned while the fake still
# runs, on any machine, however loaded. It gives up after a minute, so a failed test leaves no process behind.
WAIT_FOR_GATE = """wait_for_gate() {
  local i
  for i in $(seq 1 1200); do [ -z "$1" ] || [ -e "$1" ] && return 0; sleep 0.05; done
}
"""

# A prepare that takes a while: it records each start, waits for FAKE_PREPARE_GATE, sleeps, prints a line and exits with FAKE_PREPARE_EXIT.
FAKE_PREPARE = """#!/usr/bin/env bash
""" + WAIT_FOR_GATE + """echo "start $*" >> "$(dirname "$0")/../starts"
wait_for_gate "${FAKE_PREPARE_GATE:-}"
sleep "${FAKE_PREPARE_SECONDS:-1}"
echo "dev-instance: fake prepare $*"
exit "${FAKE_PREPARE_EXIT:-0}"
"""


# The machine's PostgreSQL tools, faked: pg_lsclusters lists FAKE_CLUSTERS (none when unset, so the machine's own clusters are never touched), and
# pg_ctlcluster and su record their arguments (su also its standard input) in the folder's `postgres` file. id says root, as in a cloud session.
FAKE_PG_LSCLUSTERS = """#!/usr/bin/env bash
[ -n "${FAKE_CLUSTERS:-}" ] && printf '%s\\n' "$FAKE_CLUSTERS"
exit 0
"""
FAKE_PG_CTLCLUSTER = """#!/usr/bin/env bash
""" + WAIT_FOR_GATE + """echo "pg_ctlcluster $*" >> "$FAKE_POSTGRES_LOG"
wait_for_gate "${FAKE_POSTGRES_GATE:-}"
"""
# rm that waits for FAKE_RM_GATE before it deletes the moved-away IKVM folders.
FAKE_RM = """#!/usr/bin/env bash
""" + WAIT_FOR_GATE + """case "$*" in *ikvm*) wait_for_gate "${FAKE_RM_GATE:-}" ;; esac
exec /bin/rm "$@"
"""
FAKE_SU = """#!/usr/bin/env bash
{ echo "su $*"; [ -t 0 ] || cat; } >> "$FAKE_POSTGRES_LOG"
"""
FAKE_ID = """#!/usr/bin/env bash
if [ "${1:-}" = -u ]; then echo 0; else exec /usr/bin/id "$@"; fi
"""


def write(path: Path, text: str, executable: bool = False) -> None:
    path.parent.mkdir(parents=True, exist_ok=True)
    path.write_text(text, encoding="utf-8")
    if executable:
        path.chmod(path.stat().st_mode | stat.S_IXUSR | stat.S_IXGRP | stat.S_IXOTH)


@unittest.skipUnless(shutil.which("bash") and shutil.which("flock"), "bash and flock are needed")
class SessionStart(unittest.TestCase):
    def setUp(self):
        self.repo = Path(tempfile.mkdtemp())
        self.addCleanup(self.cleanup)
        write(self.repo / "scripts" / "session-start.sh", SCRIPT.read_text(encoding="utf-8"), executable=True)
        write(self.repo / "scripts" / "dev-instance.sh", FAKE_PREPARE, executable=True)
        self.log = self.repo / ".dev" / "prepare.log"
        self.packages = self.repo / "nuget" / "packages"
        self.bin = self.repo / "fakebin"
        write(self.bin / "pg_lsclusters", FAKE_PG_LSCLUSTERS, executable=True)
        write(self.bin / "pg_ctlcluster", FAKE_PG_CTLCLUSTER, executable=True)
        write(self.bin / "su", FAKE_SU, executable=True)
        write(self.bin / "id", FAKE_ID, executable=True)
        write(self.bin / "rm", FAKE_RM, executable=True)
        self.postgres_log = self.repo / "postgres"

    def cleanup(self):
        # A background run may still hold its lock: wait for it before the folder goes.
        lock = self.repo / ".dev" / "session-start.lock"
        if lock.exists():
            subprocess.run(["flock", "-w", "15", str(lock), "true"])
        shutil.rmtree(self.repo, True)

    def env(self, **extra):
        env = {k: v for k, v in os.environ.items()
               if k not in ("CLAUDE_CODE_REMOTE", "DBDATAKIT_DEV_PREPARE_ON_START", "DBDATAKIT_KEEP_IKVM", "CLAUDE_ENV_FILE", "XDG_CONFIG_HOME")}
        # a NuGet cache of the test's own: the hook removes IKVM packages from the cache it is given, never the machine's
        env["NUGET_PACKAGES"] = str(self.packages)
        # the fake PostgreSQL tools come first, and the password file goes to a home of the test's own
        env["PATH"] = f"{self.bin}{os.pathsep}{os.environ['PATH']}"
        env["HOME"] = str(self.repo / "home")
        env["FAKE_POSTGRES_LOG"] = str(self.postgres_log)
        env.update(extra)
        return env

    def hook(self, **extra):
        """Runs the hook the way the harness does: the event on standard input, standard output and error captured (so the call returns only when
        every process holding them has let go). A hook that waits for what it starts in the background runs into the time-out."""
        event = json.dumps({"hook_event_name": "SessionStart", "source": "startup", "cwd": str(self.repo)})
        return subprocess.run(["bash", str(self.repo / "scripts" / "session-start.sh")], input=event, capture_output=True, text=True,
                              env=self.env(**extra), cwd=self.repo, timeout=30)

    def wait_for_end(self, timeout=15):
        deadline = time.monotonic() + timeout
        while time.monotonic() < deadline:
            if self.log.exists() and "prepare ended" in self.log.read_text(encoding="utf-8"):
                # The lock goes with the process, a moment after the last line.
                lock = self.repo / ".dev" / "session-start.lock"
                if subprocess.run(["flock", "-n", str(lock), "true"]).returncode == 0:
                    return self.log.read_text(encoding="utf-8")
            time.sleep(0.05)
        self.fail("the background prepare did not end: " + (self.log.read_text(encoding="utf-8") if self.log.exists() else "no log"))

    def starts(self):
        path = self.repo / "starts"
        return path.read_text(encoding="utf-8").splitlines() if path.exists() else []

    def test_outside_a_cloud_session_it_does_nothing(self):
        result = self.hook()
        self.assertEqual(0, result.returncode)
        self.assertEqual("", result.stdout)
        self.assertFalse((self.repo / ".dev").exists())

    def test_in_a_cloud_session_it_returns_at_once_and_prepare_writes_the_log(self):
        gate = self.repo / "release-prepare"
        result = self.hook(CLAUDE_CODE_REMOTE="true", FAKE_PREPARE_SECONDS="0", FAKE_PREPARE_GATE=str(gate))
        self.assertEqual(0, result.returncode, result.stderr)
        self.assertNotIn("prepare ended", self.log.read_text(encoding="utf-8") if self.log.exists() else "", "the hook waited for prepare")
        self.assertIn(".dev/prepare.log", result.stdout)
        gate.touch()
        log = self.wait_for_end()
        self.assertEqual(["start prepare"], self.starts())
        self.assertIn("session-start: prepare started", log)
        self.assertIn("dev-instance: fake prepare prepare", log)
        self.assertIn(", exit 0", log)

    def test_a_failed_prepare_does_not_fail_the_hook_and_its_exit_is_in_the_log(self):
        result = self.hook(CLAUDE_CODE_REMOTE="true", FAKE_PREPARE_EXIT="3", FAKE_PREPARE_SECONDS="0")
        self.assertEqual(0, result.returncode)
        self.assertIn(", exit 3", self.wait_for_end())

    def test_a_missing_prepare_does_not_fail_the_hook(self):
        (self.repo / "scripts" / "dev-instance.sh").unlink()
        result = self.hook(CLAUDE_CODE_REMOTE="true")
        self.assertEqual(0, result.returncode)
        self.assertIn(", exit 127", self.wait_for_end())

    def test_a_second_start_while_prepare_runs_leaves_it_and_its_log_alone(self):
        self.hook(CLAUDE_CODE_REMOTE="true", FAKE_PREPARE_SECONDS="3")
        deadline = time.monotonic() + 5
        while not self.starts() and time.monotonic() < deadline:
            time.sleep(0.05)
        result = self.hook(CLAUDE_CODE_REMOTE="true", FAKE_PREPARE_SECONDS="0")
        self.assertEqual(0, result.returncode)
        log = self.wait_for_end()
        self.assertEqual(["start prepare"], self.starts())
        self.assertEqual(1, log.count("prepare started"))

    def test_a_later_start_runs_prepare_again(self):
        self.hook(CLAUDE_CODE_REMOTE="true", FAKE_PREPARE_SECONDS="0")
        self.wait_for_end()
        self.hook(CLAUDE_CODE_REMOTE="true", FAKE_PREPARE_SECONDS="0")
        deadline = time.monotonic() + 10
        while len(self.starts()) < 2 and time.monotonic() < deadline:
            time.sleep(0.05)
        self.wait_for_end()
        self.assertEqual(["start prepare", "start prepare"], self.starts())

    def test_the_variable_turns_it_on_outside_the_cloud_and_off_in_it(self):
        result = self.hook(CLAUDE_CODE_REMOTE="true", DBDATAKIT_DEV_PREPARE_ON_START="0")
        self.assertEqual("", result.stdout)
        self.assertFalse((self.repo / ".dev").exists())
        result = self.hook(DBDATAKIT_DEV_PREPARE_ON_START="1", FAKE_PREPARE_SECONDS="0")
        self.assertEqual(0, result.returncode)
        self.wait_for_end()
        self.assertEqual(["start prepare"], self.starts())

    def nuget_cache(self):
        """A NuGet cache with two IKVM packages of 3 MB in all and one other package."""
        for name, size in (("ikvm", 2), ("ikvm.msbuild", 1)):
            write(self.packages / name / "8.11.2" / "lib.bin", "x" * (size * 1024 * 1024))
        write(self.packages / "newtonsoft.json" / "13.0.3" / "lib.bin", "kept")

    def test_in_a_cloud_session_it_removes_the_ikvm_packages_and_says_how_much_it_freed(self):
        self.nuget_cache()
        gate = self.repo / "release-rm"
        result = self.hook(CLAUDE_CODE_REMOTE="true", FAKE_PREPARE_SECONDS="0", FAKE_RM_GATE=str(gate))
        self.assertEqual(0, result.returncode, result.stderr)
        self.assertEqual(1, len(list(self.packages.parent.glob(".ikvm-removed.*"))), "the hook waited for the deletion")
        self.assertEqual(["newtonsoft.json"], sorted(p.name for p in self.packages.iterdir()))
        self.assertIn("The IKVM packages were removed from the NuGet cache (3 MB freed)", result.stdout)
        self.assertIn("DBDATAKIT_KEEP_IKVM=true keeps them", result.stdout)
        # the folders moved out of the cache are deleted in the background
        gate.touch()
        deadline = time.monotonic() + 10
        while list(self.packages.parent.glob(".ikvm-removed.*")) and time.monotonic() < deadline:
            time.sleep(0.05)
        self.assertEqual([], list(self.packages.parent.glob(".ikvm-removed.*")))
        self.wait_for_end()

    def test_the_variable_keeps_the_ikvm_packages(self):
        self.nuget_cache()
        result = self.hook(CLAUDE_CODE_REMOTE="true", DBDATAKIT_KEEP_IKVM="true", FAKE_PREPARE_SECONDS="0")
        self.assertEqual(0, result.returncode)
        self.assertEqual(["ikvm", "ikvm.msbuild", "newtonsoft.json"], sorted(p.name for p in self.packages.iterdir()))
        self.assertNotIn("IKVM", result.stdout)
        self.wait_for_end()

    def test_outside_a_cloud_session_the_ikvm_packages_stay(self):
        self.nuget_cache()
        result = self.hook(DBDATAKIT_DEV_PREPARE_ON_START="1", FAKE_PREPARE_SECONDS="0")
        self.assertEqual(0, result.returncode)
        self.assertEqual(["ikvm", "ikvm.msbuild", "newtonsoft.json"], sorted(p.name for p in self.packages.iterdir()))
        self.wait_for_end()

    def test_with_no_ikvm_package_it_says_nothing_about_them(self):
        result = self.hook(CLAUDE_CODE_REMOTE="true", DBDATAKIT_DEV_PREPARE_ON_START="0")
        self.assertEqual("", result.stdout)


    def wait_for_postgres(self, timeout=15):
        log = self.repo / ".dev" / "postgres.log"
        deadline = time.monotonic() + timeout
        while time.monotonic() < deadline:
            if log.exists() and ("answers on port" in log.read_text(encoding="utf-8") or "could not be set" in log.read_text(encoding="utf-8")):
                return log.read_text(encoding="utf-8"), self.postgres_log.read_text(encoding="utf-8")
            time.sleep(0.05)
        self.fail("the background start of PostgreSQL did not end: " + (log.read_text(encoding="utf-8") if log.exists() else "no log"))

    def test_in_a_cloud_session_it_starts_the_machines_postgresql_and_gives_the_session_its_connection(self):
        env_file = self.repo / "claude-env"
        gate = self.repo / "release-postgres"
        result = self.hook(CLAUDE_CODE_REMOTE="true", DBDATAKIT_DEV_PREPARE_ON_START="0", CLAUDE_ENV_FILE=str(env_file), FAKE_POSTGRES_GATE=str(gate),
                                    FAKE_CLUSTERS="16  main    5432 down   postgres /var/lib/postgresql/16/main /var/log/postgresql/postgresql-16-main.log")
        self.assertEqual(0, result.returncode, result.stderr)
        started = self.repo / ".dev" / "postgres.log"
        self.assertNotIn("answers on port", started.read_text(encoding="utf-8") if started.exists() else "", "the hook waited for PostgreSQL")
        gate.touch()
        self.assertIn("PostgreSQL 16 starts on localhost:5432 in the background (its log: .dev/postgres.log)", result.stdout)
        self.assertIn("DBDATAKIT_TEST_POSTGRES points the state suites at it", result.stdout)

        password_file = self.repo / "home" / ".config" / "dbdatakit" / "postgres-password"
        password = password_file.read_text(encoding="utf-8")
        self.assertRegex(password, r"^[0-9a-f]{32}$")
        self.assertEqual(0o600, password_file.stat().st_mode & 0o777, "only its owner reads the password")
        self.assertNotIn(password, env_file.read_text(encoding="utf-8"), "the session's environment file reads the password from its file")
        self.assertNotIn(password, result.stdout)

        log, calls = self.wait_for_postgres()
        self.assertIn("pg_ctlcluster 16 main start", calls, "a cluster that is down is started")
        self.assertIn(f"ALTER ROLE postgres PASSWORD '{password}';", calls)
        self.assertNotIn(password, "".join(line for line in calls.splitlines() if line.startswith("su ")), "the password is never on a command line")
        self.assertIn("answers on port 5432", log)

        # what a command of the session sees once its shell has read the file
        shown = subprocess.run(["bash", "-c", f"source {env_file}; echo \"$DBDATAKIT_TEST_POSTGRES|$DBDATAKIT_TEST_POSTGRES_PORT|$DBDATAKIT_TEST_POSTGRES_USER\""],
                               capture_output=True, text=True, env={k: v for k, v in os.environ.items() if not k.startswith("DBDATAKIT_TEST_")}).stdout
        self.assertEqual(f"Host=localhost;Port=5432;Username=postgres;Password={password};Database=postgres|5432|postgres\n", shown)

        # a second start keeps the password and leaves a cluster that runs alone
        self.postgres_log.unlink()
        (self.repo / ".dev" / "postgres.log").unlink()
        self.hook(CLAUDE_CODE_REMOTE="true", DBDATAKIT_DEV_PREPARE_ON_START="0", CLAUDE_ENV_FILE=str(env_file),
                  FAKE_CLUSTERS="16  main    5432 online postgres /var/lib/postgresql/16/main /var/log/postgresql/postgresql-16-main.log")
        _, calls = self.wait_for_postgres()
        self.assertNotIn("pg_ctlcluster", calls)
        self.assertEqual(password, password_file.read_text(encoding="utf-8"))

    def test_a_machine_without_postgresql_or_outside_the_cloud_gets_no_connection(self):
        env_file = self.repo / "claude-env"
        result = self.hook(CLAUDE_CODE_REMOTE="true", DBDATAKIT_DEV_PREPARE_ON_START="0", CLAUDE_ENV_FILE=str(env_file))
        self.assertNotIn("PostgreSQL", result.stdout)
        self.assertFalse(env_file.exists())
        result = self.hook(DBDATAKIT_DEV_PREPARE_ON_START="0", CLAUDE_ENV_FILE=str(env_file),
                              FAKE_CLUSTERS="16  main    5432 down   postgres /var/lib/postgresql/16/main /var/log/postgresql/postgresql-16-main.log")
        self.assertEqual("", result.stdout)
        self.assertFalse(env_file.exists())
        self.assertFalse(self.postgres_log.exists())


class Settings(unittest.TestCase):
    def test_the_repository_settings_run_the_hook_at_startup_and_resume(self):
        settings = json.loads((ROOT / ".claude" / "settings.json").read_text(encoding="utf-8"))
        entries = settings["hooks"]["SessionStart"]
        self.assertEqual(1, len(entries))
        self.assertEqual("startup|resume", entries[0]["matcher"])
        command = entries[0]["hooks"][0]["command"]
        self.assertIn("$CLAUDE_PROJECT_DIR/scripts/session-start.sh", command)
        self.assertTrue(command.rstrip().endswith("exit 0"), "the hook's command must not fail the session")

    @unittest.skipUnless(shutil.which("bash"), "bash is needed")
    def test_the_command_succeeds_when_the_script_is_missing(self):
        command = json.loads((ROOT / ".claude" / "settings.json").read_text(encoding="utf-8"))["hooks"]["SessionStart"][0]["hooks"][0]["command"]
        with tempfile.TemporaryDirectory() as empty:
            result = subprocess.run(["bash", "-c", command], capture_output=True, text=True, timeout=10,
                                    env={**os.environ, "CLAUDE_PROJECT_DIR": empty, "CLAUDE_CODE_REMOTE": "true"})
        self.assertEqual(0, result.returncode, result.stderr)


if __name__ == "__main__":
    unittest.main()
