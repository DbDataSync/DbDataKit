"""The Bash hook that refuses a bulk git add or git commit -a staging a large file (.claude/hooks/bulk-add-size-guard.py)."""
import importlib.util
import json
import os
import shutil
import subprocess
import sys
import tempfile
import unittest

HOOK = os.path.join(os.path.dirname(__file__), "..", "..", ".claude", "hooks", "bulk-add-size-guard.py")
_spec = importlib.util.spec_from_file_location("bulk_add_size_guard", HOOK)
hook = importlib.util.module_from_spec(_spec)
_spec.loader.exec_module(hook)

BIG = hook.LIMIT_BYTES * 2
SMALL = 100


def git(cwd, *args):
    subprocess.run(["git", "-c", "user.email=t@example.com", "-c", "user.name=t", *args], cwd=cwd, check=True, capture_output=True)


class BulkAddSizeGuard(unittest.TestCase):
    def setUp(self):
        self.repo = tempfile.mkdtemp(prefix="bulk-add-guard-")
        self.addCleanup(shutil.rmtree, self.repo, ignore_errors=True)
        git(self.repo, "init", "-q")
        self.write("README.md", SMALL)
        git(self.repo, "add", "README.md")
        git(self.repo, "commit", "-qm", "init")

    def write(self, rel, size):
        path = os.path.join(self.repo, rel)
        os.makedirs(os.path.dirname(path), exist_ok=True)
        with open(path, "wb") as f:
            f.write(b"x" * size)

    def run_hook(self, command, cwd=None):
        payload = json.dumps({"tool_name": "Bash", "tool_input": {"command": command}, "cwd": cwd or self.repo})
        done = subprocess.run([sys.executable, "-I", HOOK], input=payload, capture_output=True, text=True)
        return done.returncode, done.stderr

    def assert_refused(self, command, *files, cwd=None):
        code, err = self.run_hook(command, cwd)
        self.assertEqual(2, code, err)
        for f in files:
            self.assertIn(f, err)
            self.assertIn(f"{BIG:,} bytes", err)

    def assert_allowed(self, command, cwd=None):
        code, err = self.run_hook(command, cwd)
        self.assertEqual(0, code, err)

    def test_git_add_all_with_a_new_large_file_is_refused_with_its_name_and_size(self):
        self.write("data/dump.bin", BIG)
        self.write("notes.txt", SMALL)
        self.assert_refused("git add -A", "data/dump.bin")
        self.assert_refused("git add --all && git commit -m x", "data/dump.bin")
        self.assert_refused("git add .", "data/dump.bin")
        self.assert_refused("git add data", "data/dump.bin")

    def test_git_add_all_with_only_small_files_is_allowed(self):
        self.write("a.txt", SMALL)
        self.write("sub/b.txt", hook.LIMIT_BYTES)  # at the limit, not over it
        self.assert_allowed("git add -A")

    def test_a_large_file_added_by_its_path_is_allowed(self):
        self.write("path/to/big.file", BIG)
        self.assert_allowed("git add path/to/big.file")
        self.assert_allowed("git add -A -- path/to/big.file")
        self.assert_allowed("cd path && git add to/big.file")
        self.assert_allowed(f"git add {os.path.join(self.repo, 'path/to/big.file')}")

    def test_cd_into_a_folder_then_git_add_dot_is_refused(self):
        self.write("sub/big.bin", BIG)
        self.assert_refused("cd sub && git add .", "sub/big.bin")
        self.assert_refused(f"cd {self.repo}/sub; git add .", "sub/big.bin", cwd=tempfile.gettempdir())
        self.assert_refused(f"git -C {self.repo}/sub add .", "sub/big.bin", cwd=tempfile.gettempdir())

    def test_cd_into_a_folder_with_only_small_files_is_allowed(self):
        self.write("sub/small.txt", SMALL)
        self.write("other/big.bin", BIG)
        self.assert_allowed("cd sub && git add .")

    def test_git_add_update_refuses_a_large_change_to_a_tracked_file(self):
        self.write("tracked.bin", SMALL)
        git(self.repo, "add", "tracked.bin")
        git(self.repo, "commit", "-qm", "tracked")
        self.write("tracked.bin", BIG)
        self.write("untracked.bin", BIG)
        code, err = self.run_hook("git add -u")
        self.assertEqual(2, code, err)
        self.assertIn("tracked.bin", err)
        self.assertNotIn("untracked.bin", err)

    def test_git_commit_am_with_a_large_modified_tracked_file_is_refused(self):
        self.write("tracked.bin", SMALL)
        git(self.repo, "add", "tracked.bin")
        git(self.repo, "commit", "-qm", "tracked")
        self.write("tracked.bin", BIG)
        self.assert_refused("git commit -am msg", "tracked.bin")
        self.assert_refused("git commit -a -m msg", "tracked.bin")
        self.assert_refused('git commit --all -m "$(cat <<\'EOF\'\nmessage\nEOF\n)"', "tracked.bin")
        self.assert_allowed("git commit -m msg")  # what is staged is what was added on purpose
        self.assert_allowed("git commit -ma")  # the message "a", not --all

    def test_deleting_a_large_tracked_file_is_allowed(self):
        self.write("tracked.bin", BIG)
        git(self.repo, "add", "tracked.bin")
        git(self.repo, "commit", "-qm", "tracked")
        os.remove(os.path.join(self.repo, "tracked.bin"))
        self.assert_allowed("git add -A")
        self.assert_allowed("git commit -am gone")

    def test_unrelated_commands_are_allowed(self):
        self.write("big.bin", BIG)
        for command in ("ls -la", "git status", "git diff", "echo git add -A", "python3 -I scripts/checks.py", "git log --oneline -3",
                        "git add -p", "cd $HOME && git add -A"):
            with self.subTest(command=command):
                self.assert_allowed(command)

    def test_a_folder_outside_a_repository_or_a_failing_git_is_allowed(self):
        outside = tempfile.mkdtemp(prefix="bulk-add-guard-outside-")
        self.addCleanup(shutil.rmtree, outside, ignore_errors=True)
        self.assert_allowed("git add -A", cwd=outside)
        self.assert_allowed("mkdir new && cd new && git add -A")
        self.assert_allowed("git add no/such/file")

    def test_commit_all_reads_short_option_clusters(self):
        self.assertTrue(hook.commit_all(["-am", "x"]))
        self.assertTrue(hook.commit_all(["-qa"]))
        self.assertTrue(hook.commit_all(["-m", "x", "--all"]))
        self.assertFalse(hook.commit_all(["-m", "-a"]))
        self.assertFalse(hook.commit_all(["-ma"]))
        self.assertFalse(hook.commit_all(["--amend", "--no-edit"]))
        self.assertFalse(hook.commit_all(["--author", "-a", "-m", "x"]))


if __name__ == "__main__":
    unittest.main()
