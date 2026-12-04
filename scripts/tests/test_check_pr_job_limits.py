import os
import shutil
import sys
import tempfile
import unittest

sys.path.insert(0, os.path.join(os.path.dirname(__file__), ".."))
import check_pr_job_limits as check  # noqa: E402

ROOT = os.path.abspath(os.path.join(os.path.dirname(__file__), "..", ".."))
FULL = "${{ github.event_name == 'pull_request' && !contains(github.event.pull_request.labels.*.name, 'ci:full') && %d || %d }}"


def workflow(*jobs):
    return "name: W\non:\n  workflow_call:\njobs:\n" + "".join(jobs)


def job(name, timeout=None, uses=None):
    text = f"  {name}:\n"
    if uses:
        return text + f"    uses: ./.github/workflows/{uses}\n"
    text += "    runs-on: ubuntu-latest\n"
    if timeout is not None:
        text += f"    timeout-minutes: {timeout}\n"
    return text + "    steps:\n      - run: echo hi\n"


class PullRequestJobLimits(unittest.TestCase):
    def setUp(self):
        self.root = tempfile.mkdtemp()
        self.addCleanup(shutil.rmtree, self.root, True)
        os.makedirs(os.path.join(self.root, ".github", "workflows"))

    def write(self, name, text):
        with open(os.path.join(self.root, ".github", "workflows", name), "w", encoding="utf-8") as f:
            f.write(text)

    def test_the_repositorys_workflows_pass(self):
        self.assertEqual(check.check(ROOT), [])

    def test_a_called_workflows_job_over_the_limit_is_named(self):
        self.write("pull-request.yml", workflow(job("affected", 5), job("suite", uses="suite.yml")))
        self.write("suite.yml", workflow(job("fast", 20), job("slow", 25)))
        problems = check.check(self.root)
        self.assertEqual(len(problems), 1)
        self.assertIn("suite.yml: job slow: a pull request gives it 25 minutes", problems[0])

    def test_a_workflow_called_through_another_is_checked(self):
        self.write("pull-request.yml", workflow(job("suite", uses="suite.yml")))
        self.write("suite.yml", workflow(job("inner", uses="_inner.yml")))
        self.write("_inner.yml", workflow(job("test")))
        problems = check.check(self.root)
        self.assertEqual(problems, [".github/workflows/_inner.yml: job test has no timeout-minutes; a pull request's job stops within 20 minutes"])

    def test_a_longer_limit_for_full_runs_passes_when_the_pull_requests_limit_is_within_bounds(self):
        self.write("pull-request.yml", workflow(job("a", FULL % (20, 45)), job("b", FULL % (25, 45))))
        problems = check.check(self.root)
        self.assertEqual(len(problems), 1)
        self.assertIn("job b: a pull request gives it 25 minutes", problems[0])

    def test_another_expression_is_refused_since_its_pull_request_limit_cannot_be_read(self):
        self.write("pull-request.yml", workflow(job("a", "${{ github.event_name == 'pull_request' && 20 || 45 }}")))
        problems = check.check(self.root)
        self.assertEqual(len(problems), 1)
        self.assertIn("give a number up to 20, or the form", problems[0])

    def test_a_workflow_no_pull_request_calls_is_not_checked(self):
        self.write("pull-request.yml", workflow(job("a", 5)))
        self.write("promotion.yml", workflow(job("long", 300)))
        self.assertEqual(check.check(self.root), [])

    def test_a_comment_after_the_number_or_the_expression_is_ignored(self):
        self.write("pull-request.yml", workflow(job("a", "15   # a hang should fail"), job("b", FULL % (20, 30) + "   # about 12 minutes")))
        self.assertEqual(check.check(self.root), [])


if __name__ == "__main__":
    unittest.main()
