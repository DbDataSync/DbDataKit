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

# A prepare that takes a while: it records each start, sleeps, prints a line and exits with FAKE_PREPARE_EXIT.
FAKE_PREPARE = """#!/usr/bin/env bash
echo "start $*" >> "$(dirname "$0")/../starts"
sleep "${FAKE_PREPARE_SECONDS:-1}"
echo "dev-instance: fake prepare $*"
exit "${FAKE_PREPARE_EXIT:-0}"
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

    def cleanup(self):
        # A background run may still hold its lock: wait for it before the folder goes.
        lock = self.repo / ".dev" / "session-start.lock"
        if lock.exists():
            subprocess.run(["flock", "-w", "15", str(lock), "true"])
        shutil.rmtree(self.repo, True)

    def env(self, **extra):
        env = {k: v for k, v in os.environ.items() if k not in ("CLAUDE_CODE_REMOTE", "DBDATAKIT_DEV_PREPARE_ON_START", "DBDATAKIT_KEEP_IKVM")}
        # a NuGet cache of the test's own: the hook removes IKVM packages from the cache it is given, never the machine's
        env["NUGET_PACKAGES"] = str(self.packages)
        env.update(extra)
        return env

    def hook(self, **extra):
        """Runs the hook the way the harness does: the event on standard input, standard output and error captured (so the call returns only when
        every process holding them has let go). Returns the result and the seconds it took."""
        event = json.dumps({"hook_event_name": "SessionStart", "source": "startup", "cwd": str(self.repo)})
        started = time.monotonic()
        result = subprocess.run(["bash", str(self.repo / "scripts" / "session-start.sh")], input=event, capture_output=True, text=True,
                                env=self.env(**extra), cwd=self.repo, timeout=30)
        return result, time.monotonic() - started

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
        result, _ = self.hook()
        self.assertEqual(0, result.returncode)
        self.assertEqual("", result.stdout)
        self.assertFalse((self.repo / ".dev").exists())

    def test_in_a_cloud_session_it_returns_at_once_and_prepare_writes_the_log(self):
        result, seconds = self.hook(CLAUDE_CODE_REMOTE="true", FAKE_PREPARE_SECONDS="3")
        self.assertEqual(0, result.returncode, result.stderr)
        self.assertLess(seconds, 1.5, "the hook waited for prepare")
        self.assertIn(".dev/prepare.log", result.stdout)
        log = self.wait_for_end()
        self.assertEqual(["start prepare"], self.starts())
        self.assertIn("session-start: prepare started", log)
        self.assertIn("dev-instance: fake prepare prepare", log)
        self.assertIn(", exit 0", log)

    def test_a_failed_prepare_does_not_fail_the_hook_and_its_exit_is_in_the_log(self):
        result, _ = self.hook(CLAUDE_CODE_REMOTE="true", FAKE_PREPARE_EXIT="3", FAKE_PREPARE_SECONDS="0")
        self.assertEqual(0, result.returncode)
        self.assertIn(", exit 3", self.wait_for_end())

    def test_a_missing_prepare_does_not_fail_the_hook(self):
        (self.repo / "scripts" / "dev-instance.sh").unlink()
        result, _ = self.hook(CLAUDE_CODE_REMOTE="true")
        self.assertEqual(0, result.returncode)
        self.assertIn(", exit 127", self.wait_for_end())

    def test_a_second_start_while_prepare_runs_leaves_it_and_its_log_alone(self):
        self.hook(CLAUDE_CODE_REMOTE="true", FAKE_PREPARE_SECONDS="3")
        deadline = time.monotonic() + 5
        while not self.starts() and time.monotonic() < deadline:
            time.sleep(0.05)
        result, _ = self.hook(CLAUDE_CODE_REMOTE="true", FAKE_PREPARE_SECONDS="0")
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
        result, _ = self.hook(CLAUDE_CODE_REMOTE="true", DBDATAKIT_DEV_PREPARE_ON_START="0")
        self.assertEqual("", result.stdout)
        self.assertFalse((self.repo / ".dev").exists())
        result, _ = self.hook(DBDATAKIT_DEV_PREPARE_ON_START="1", FAKE_PREPARE_SECONDS="0")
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
        result, seconds = self.hook(CLAUDE_CODE_REMOTE="true", FAKE_PREPARE_SECONDS="0")
        self.assertEqual(0, result.returncode, result.stderr)
        self.assertLess(seconds, 5, "the hook waited for the deletion")
        self.assertEqual(["newtonsoft.json"], sorted(p.name for p in self.packages.iterdir()))
        self.assertIn("The IKVM packages were removed from the NuGet cache (3 MB freed)", result.stdout)
        self.assertIn("DBDATAKIT_KEEP_IKVM=true keeps them", result.stdout)
        # the folders moved out of the cache are deleted in the background
        deadline = time.monotonic() + 10
        while list(self.packages.parent.glob(".ikvm-removed.*")) and time.monotonic() < deadline:
            time.sleep(0.05)
        self.assertEqual([], list(self.packages.parent.glob(".ikvm-removed.*")))
        self.wait_for_end()

    def test_the_variable_keeps_the_ikvm_packages(self):
        self.nuget_cache()
        result, _ = self.hook(CLAUDE_CODE_REMOTE="true", DBDATAKIT_KEEP_IKVM="true", FAKE_PREPARE_SECONDS="0")
        self.assertEqual(0, result.returncode)
        self.assertEqual(["ikvm", "ikvm.msbuild", "newtonsoft.json"], sorted(p.name for p in self.packages.iterdir()))
        self.assertNotIn("IKVM", result.stdout)
        self.wait_for_end()

    def test_outside_a_cloud_session_the_ikvm_packages_stay(self):
        self.nuget_cache()
        result, _ = self.hook(DBDATAKIT_DEV_PREPARE_ON_START="1", FAKE_PREPARE_SECONDS="0")
        self.assertEqual(0, result.returncode)
        self.assertEqual(["ikvm", "ikvm.msbuild", "newtonsoft.json"], sorted(p.name for p in self.packages.iterdir()))
        self.wait_for_end()

    def test_with_no_ikvm_package_it_says_nothing_about_them(self):
        result, _ = self.hook(CLAUDE_CODE_REMOTE="true", DBDATAKIT_DEV_PREPARE_ON_START="0")
        self.assertEqual("", result.stdout)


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
