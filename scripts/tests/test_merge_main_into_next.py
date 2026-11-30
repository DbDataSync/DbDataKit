import os
import subprocess
import sys
import tempfile
import unittest
import unittest.mock

sys.path.insert(0, os.path.join(os.path.dirname(__file__), ".."))
sys.path.insert(0, os.path.dirname(__file__))
import merge_main_into_next as merge  # noqa: E402
from gitenv import clean_env  # noqa: E402

IDENTITY = {"GIT_AUTHOR_NAME": "t", "GIT_AUTHOR_EMAIL": "t@t", "GIT_COMMITTER_NAME": "t", "GIT_COMMITTER_EMAIL": "t@t"}


def run(cwd, *args):
    result = subprocess.run(["git", *args], cwd=cwd, capture_output=True, text=True, env=clean_env(IDENTITY))
    assert result.returncode == 0, result.stderr
    return result.stdout.strip()


class MergeMainIntoNext(unittest.TestCase):
    """A bare remote with `main` and `next`, a clone where people push, and a second clone where the script runs (as the workflow's checkout)."""

    def setUp(self):
        self.tmp = tempfile.TemporaryDirectory()
        root = self.tmp.name
        self.remote = os.path.join(root, "remote.git")
        self.people = os.path.join(root, "people")
        self.ci = os.path.join(root, "ci")
        run(root, "init", "--bare", "-b", "main", self.remote)
        run(root, "clone", self.remote, self.people)
        run(self.people, "checkout", "-b", "main")
        with open(os.path.join(self.people, "a.txt"), "w") as f:
            f.write("one\n")
        run(self.people, "add", "a.txt")
        run(self.people, "commit", "-m", "one")
        run(self.people, "push", "origin", "main", "main:refs/heads/next")
        run(root, "clone", self.remote, self.ci)
        self.env = unittest.mock.patch.dict(os.environ, clean_env(IDENTITY), clear=True)
        self.env.start()
        self.cwd0 = os.getcwd()
        os.chdir(self.ci)

    def tearDown(self):
        os.chdir(self.cwd0)
        self.env.stop()
        self.tmp.cleanup()

    def commit(self, branch, name, text):
        run(self.people, "fetch", "origin")
        run(self.people, "checkout", "-B", branch, f"origin/{branch}")
        with open(os.path.join(self.people, name), "w") as f:
            f.write(text)
        run(self.people, "add", name)
        run(self.people, "commit", "-m", f"{branch}: {name}")
        run(self.people, "push", "origin", f"{branch}:refs/heads/{branch}")

    def head(self, branch):
        return run(self.people, "ls-remote", "origin", f"refs/heads/{branch}").split()[0]

    def contains(self, branch, commit):
        run(self.people, "fetch", "origin")
        return subprocess.run(["git", "merge-base", "--is-ancestor", commit, f"origin/{branch}"], cwd=self.people, env=clean_env()).returncode == 0

    def test_next_that_contains_main_is_left_alone(self):
        before = self.head("next")
        code, lines = merge.run(apply=True)
        self.assertEqual(0, code, lines)
        self.assertIn("nothing to do", lines[0])
        self.assertEqual(before, self.head("next"))

    def test_next_with_nothing_of_its_own_is_fast_forwarded(self):
        self.commit("main", "plan.md", "a plan\n")
        code, lines = merge.run(apply=True)
        self.assertEqual(0, code, lines)
        self.assertIn("Fast-forwarded", lines[0])
        self.assertEqual(self.head("main"), self.head("next"))

    def test_a_planning_push_to_main_reaches_next_by_a_merge(self):
        self.commit("next", "code.cs", "code\n")
        self.commit("main", "plan.md", "a plan\n")
        main_sha, next_sha = self.head("main"), self.head("next")
        code, lines = merge.run(apply=True)
        self.assertEqual(0, code, lines)
        self.assertIn("Merged 'main'", lines[0])
        self.assertTrue(self.contains("next", main_sha))
        self.assertTrue(self.contains("next", next_sha))
        parents = run(self.people, "rev-list", "--parents", "-n", "1", "origin/next").split()
        self.assertEqual([next_sha, main_sha], parents[1:])
        self.assertEqual(main_sha, self.head("main"), "main is never written")

    def test_a_dry_run_pushes_nothing(self):
        self.commit("next", "code.cs", "code\n")
        self.commit("main", "plan.md", "a plan\n")
        before = self.head("next")
        code, lines = merge.run(apply=False)
        self.assertEqual(0, code, lines)
        self.assertIn("Would push", lines[0])
        self.assertEqual(before, self.head("next"))

    def test_a_conflict_fails_names_the_files_and_leaves_next_as_it_was(self):
        self.commit("next", "a.txt", "from next\n")
        self.commit("main", "a.txt", "from main\n")
        before = self.head("next")
        code, lines = merge.run(apply=True)
        self.assertEqual(1, code, lines)
        self.assertIn("conflicts in 1 file(s)", lines[0])
        self.assertIn("  a.txt", lines)
        self.assertTrue(any("never forces" in line for line in lines), lines)
        self.assertEqual(before, self.head("next"))
        self.assertEqual("", run(self.ci, "status", "--porcelain"), "the aborted merge leaves a clean checkout")

    def test_a_missing_next_fails_and_says_how_to_create_it(self):
        run(self.people, "push", "origin", "--delete", "next")
        code, lines = merge.run(apply=True)
        self.assertEqual(2, code, lines)
        self.assertIn("does not exist", lines[0])
        self.assertIn("refs/heads/next", lines[0])

    def test_next_that_moved_during_the_run_is_tried_again(self):
        self.commit("next", "code.cs", "code\n")
        self.commit("main", "plan.md", "a plan\n")
        real_attempt = merge.attempt
        calls = []

        def attempt(remote, apply):
            if not calls:
                # A pull request merges into next between the fetch and the push.
                calls.append(1)
                state = real_attempt(remote, False)
                self.commit("next", "more.cs", "more\n")
                pushed = subprocess.run(["git", "push", remote, f"{merge.rev('HEAD')}:refs/heads/next"], capture_output=True, text=True)
                self.assertNotEqual(0, pushed.returncode)
                return ("moved", "Pushing the merge was refused: next moved", [])
            calls.append(2)
            return real_attempt(remote, apply)

        with unittest.mock.patch.object(merge, "attempt", attempt):
            code, lines = merge.run(apply=True)
        self.assertEqual(0, code, lines)
        self.assertEqual([1, 2], calls)
        self.assertTrue(self.contains("next", self.head("main")))
        self.assertTrue(run(self.people, "log", "--format=%s", "origin/next").count("next: more.cs") == 1)


if __name__ == "__main__":
    unittest.main()
