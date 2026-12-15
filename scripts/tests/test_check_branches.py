import os
import shutil
import sys
import tempfile
import unittest

sys.path.insert(0, os.path.join(os.path.dirname(__file__), ".."))
import check_branches as check  # noqa: E402

REPO = os.path.abspath(os.path.join(os.path.dirname(__file__), "..", ".."))

WORKFLOW_OK = """name: X
on:
  pull_request:
    branches: [dev]
  push:
    branches:
      - dev
jobs:
  x:
    runs-on: ubuntu-latest
    steps:
      - run: git push origin "refs/tags/x/v1"
"""


class Tree:
    def __init__(self, files):
        self.root = tempfile.mkdtemp()
        for rel, text in files.items():
            path = os.path.join(self.root, rel)
            os.makedirs(os.path.dirname(path), exist_ok=True)
            with open(path, "w", encoding="utf-8") as f:
                f.write(text)

    def problems(self):
        return check.problems(self.root)

    def close(self):
        shutil.rmtree(self.root, ignore_errors=True)


def problems_of(files):
    tree = Tree(files)
    try:
        return tree.problems()
    finally:
        tree.close()


def step(command):
    return WORKFLOW_OK.replace('git push origin "refs/tags/x/v1"', command)


class DirectPushes(unittest.TestCase):
    def test_the_repository_passes(self):
        self.assertEqual([], check.problems(REPO))
        self.assertEqual(0, check.main(["x", REPO]))

    def test_a_clean_workflow_passes(self):
        self.assertEqual([], problems_of({".github/workflows/x.yml": WORKFLOW_OK}))

    def test_a_planted_push_to_main_fails_and_names_the_line(self):
        found = problems_of({".github/workflows/x.yml": step("git push origin HEAD:main")})
        self.assertEqual([".github/workflows/x.yml:12: `git push` writes main (`HEAD:main`)"], found)

    def test_every_spelling_of_main_fails(self):
        for command in ("git push origin main", "git push origin +abc:refs/heads/main", "git push -u origin main",
                        "git -C repo push origin x:main", 'git push origin "$SHA:${{ github.event.repository.default_branch }}"',
                        "git push --force origin dev:main && echo done"):
            with self.subTest(command=command):
                found = problems_of({".github/workflows/x.yml": step(command)})
                self.assertEqual(1, len(found), found)
                self.assertIn("writes main", found[0])

    def test_every_spelling_of_test_fails(self):
        for command in ("git push origin test", 'git push origin "$SHA:refs/heads/test"', "git push origin +abc:test"):
            with self.subTest(command=command):
                found = problems_of({"scripts/x.sh": command + "\n"})
                self.assertEqual(1, len(found), found)
                self.assertIn("writes test", found[0])

    def test_pushes_of_every_branch_or_of_no_named_branch_fail(self):
        for command, words in (("git push --all origin", "every branch"), ("git push --mirror origin", "every branch"),
                               ("git push", "names no destination"), ("git push origin", "names no destination"),
                               ("git push origin HEAD", "whatever branch is checked out")):
            with self.subTest(command=command):
                found = problems_of({"scripts/x.sh": command + "\n"})
                self.assertEqual(1, len(found), found)
                self.assertIn(words, found[0])

    def test_pushes_to_other_branches_and_tags_pass(self):
        script = "\n".join([
            'git push origin "$SHA:refs/heads/dev"',
            "git push origin backup/ci-13",
            "git push origin x:refs/heads/testing",
            'git push origin "HEAD:refs/heads/$BRANCH"',
            "git push --tags",
            'git push origin --delete "$NAME"',
            "git push origin x:refs/heads/maintenance 2>&1 | tail -1",
            "# git push origin main   (a comment)",
        ]) + "\n"
        self.assertEqual([], problems_of({"scripts/x.sh": script}))

    def test_a_continued_line_is_read_whole(self):
        found = problems_of({"scripts/x.sh": "git push \\\n  origin \\\n  HEAD:main\n"})
        self.assertEqual(["scripts/x.sh:1: `git push` writes main (`HEAD:main`)"], found)

    def test_python_calls_with_a_literal_main_fail(self):
        found = problems_of({"scripts/x.py": 'git("push", remote, "HEAD:refs/heads/main")\ngit("push", remote, f"{sha}:refs/heads/dev")\n'
                                             'run(["git", "push", "--mirror", remote])\n'})
        self.assertEqual(["scripts/x.py:1: a push to test or main (a literal destination `test` or `main`)",
                          "scripts/x.py:3: a push of every branch, test and main among them"], found)

    def test_api_writes_to_main_fail_and_reads_pass(self):
        found = problems_of({"scripts/x.sh": "\n".join([
            'gh api --method PATCH "repos/$R/git/refs/heads/main" -f sha="$SHA"',
            'gh api "repos/$R/git/refs/heads/main" --jq .object.sha',
            'gh api -X POST "repos/$R/merges" -f base=main -f head=dev',
            'gh api -X POST "repos/$R/git/refs/heads/test" -f sha="$SHA"',
        ]) + "\n"})
        self.assertEqual(["scripts/x.sh:1: a GitHub API call that writes the ref test or main", "scripts/x.sh:3: a GitHub API merge into test or main",
                          "scripts/x.sh:4: a GitHub API call that writes the ref test or main"], found)

    def test_an_action_that_pushes_fails(self):
        found = problems_of({".github/workflows/x.yml": WORKFLOW_OK.replace('- run: git push origin "refs/tags/x/v1"',
                                                                               "- uses: stefanzweifel/git-auto-commit-action@v5")})
        self.assertEqual(1, len(found), found)
        self.assertIn("pushes commits", found[0])

    def test_the_promotion_run_is_allowed_and_nothing_else(self):
        self.assertIn(".github/workflows/promotion.yml", check.ALLOWED)
        files = {".github/workflows/promotion.yml": step('git push origin "$SHA:refs/heads/main" && git push origin "$SHA:refs/heads/test"'),
                 ".github/workflows/other.yml": step('git push origin "$SHA:refs/heads/main"')}
        found = problems_of(files)
        self.assertEqual(1, len(found), found)
        self.assertTrue(found[0].startswith(".github/workflows/other.yml:"), found)

    def test_the_promotion_run_may_not_force_its_push(self):
        for command in ('git push --force origin "$SHA:refs/heads/main"', 'git push -f origin "$SHA:refs/heads/$TARGET"',
                        'git push --force-with-lease=main origin "$SHA:refs/heads/main"', 'git push origin "+$SHA:refs/heads/main"'):
            with self.subTest(command=command):
                found = problems_of({".github/workflows/promotion.yml": step(command)})
                self.assertEqual(1, len(found), found)
                self.assertIn("forces the push", found[0])
                self.assertTrue(found[0].startswith(".github/workflows/promotion.yml:12:"), found)
        self.assertEqual([], problems_of({".github/workflows/promotion.yml": step('git push origin "$SHA:refs/heads/$TARGET"')}))

    def test_only_the_status_page_writes_status_and_it_writes_nothing_else(self):
        writer = check.STATUS_WRITER
        self.assertEqual([], problems_of({writer: step('git push origin "$commit:refs/heads/status"')}))
        found = problems_of({".github/workflows/other.yml": step('git push origin "$commit:refs/heads/status"'),
                             "scripts/x.sh": "git push origin HEAD:status\n",
                             "scripts/x.py": 'git("push", "origin", "abc:refs/heads/status")\n'})
        self.assertEqual(3, len(found), found)
        self.assertTrue(all("only the status page's workflow" in f for f in found), found)
        for command in ('git push origin "$commit:refs/heads/dev"', 'git push origin "$commit:refs/heads/status" "$commit:refs/heads/x"',
                        'git push origin "$commit:refs/heads/$BRANCH"'):
            with self.subTest(command=command):
                found = problems_of({writer: step(command)})
                self.assertEqual(1, len(found), found)
                self.assertIn("pushes only to `refs/heads/status`", found[0])
        for command in ('git push --force origin "$commit:refs/heads/status"', 'git push origin "+$commit:refs/heads/status"'):
            with self.subTest(command=command):
                found = problems_of({writer: step(command)})
                self.assertEqual(1, len(found), found)
                self.assertIn("never forced", found[0])

    def test_tests_and_dependencies_are_not_read(self):
        self.assertEqual([], problems_of({"scripts/tests/test_x.py": 'git("push", "origin", "main")\n',
                                          "Shared/web/node_modules/x/run.sh": "git push origin main\n"}))


class WorkflowsForDev(unittest.TestCase):
    def test_a_workflow_for_another_branch_than_dev_fails_on_each_trigger(self):
        text = WORKFLOW_OK.replace("branches: [dev]", "branches: [main, next]").replace("      - dev\n", "      - dev\n      - test\n")
        found = problems_of({".github/workflows/x.yml": text})
        self.assertEqual([".github/workflows/x.yml:4: runs on pull requests into main, next: list only dev in its `branches:` (test and main move "
                          "only by the promotion run, whose pushes start no workflow, and nobody opens a pull request into them)",
                          ".github/workflows/x.yml:6: runs on pushes to test: list only dev in its `branches:` (test and main move only by the "
                          "promotion run, whose pushes start no workflow, and nobody opens a pull request into them)"], found)

    def test_a_trigger_with_no_branch_filter_passes(self):
        text = "on:\n  pull_request:\n    paths: ['x/**']\n  push:\n    tags: ['v*']\njobs: {}\n"
        self.assertEqual([], problems_of({".github/workflows/x.yml": text}))

    def test_the_branches_of_one_trigger_are_read(self):
        self.assertEqual((["dev"], 4), check.trigger_branches(WORKFLOW_OK, "pull_request"))
        self.assertEqual((["dev"], 6), check.trigger_branches(WORKFLOW_OK, "push"))
        self.assertEqual((None, 0), check.trigger_branches(WORKFLOW_OK, "schedule"))


if __name__ == "__main__":
    unittest.main()
