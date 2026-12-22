import io
import json
import os
import sys
import unittest
import unittest.mock

sys.path.insert(0, os.path.join(os.path.dirname(__file__), ".."))
import ci_required  # noqa: E402

REPO = os.path.abspath(os.path.join(os.path.dirname(__file__), "..", ".."))
# REPORTED_ONLY names no job today: the tests give it one, a Windows job of the distribution files whose runner is lost at times
LOST = "dist / windows install"
OTHER = "dist / linux install"
REPORTED = unittest.mock.patch.dict(ci_required.REPORTED_ONLY, {"dist": ("windows install",)})


class FakeJobs:
    def __init__(self, jobs):
        self.jobs = jobs

    def get(self, path):
        assert "/actions/runs/7/jobs?filter=latest" in path, path
        return {"jobs": self.jobs}


def check(needs, jobs, skipped_passes=True, run_id="7"):
    args = type("Args", (), {"needs": json.dumps(needs), "run_id": run_id, "repo": "o/r", "skipped_passes": skipped_passes})
    out = io.StringIO()
    code = ci_required.command_check(args, FakeJobs(jobs).get, out)
    return code, out.getvalue()


@REPORTED
class SplitTests(unittest.TestCase):
    def test_a_failed_reported_only_job_alone_is_reported_not_blocking(self):
        blocking, reported = ci_required.split({"dist": {"result": "failure"}, "sync": {"result": "success"}}, [LOST])
        self.assertEqual([], blocking)
        self.assertEqual([("dist", "failure", ["windows install"])], reported)

    def test_a_failed_job_of_the_same_suite_that_is_not_listed_still_blocks(self):
        blocking, reported = ci_required.split({"dist": {"result": "failure"}}, [LOST, OTHER])
        self.assertEqual([("dist", "failure")], blocking)
        self.assertEqual([], reported)

    def test_without_the_job_list_or_when_skipped_the_suite_blocks(self):
        self.assertEqual([("dist", "cancelled")], ci_required.split({"dist": {"result": "cancelled"}}, None)[0])
        self.assertEqual([("dist", "skipped")], ci_required.split({"dist": {"result": "skipped"}}, [])[0])
        self.assertEqual([("dist", "failure")], ci_required.split({"dist": {"result": "failure"}}, [])[0])

    def test_other_suites_are_never_reported_only(self):
        blocking, reported = ci_required.split({"console": {"result": "failure"}}, ["console / servers"])
        self.assertEqual([("console", "failure")], blocking)
        self.assertEqual([], reported)


@REPORTED
class CheckTests(unittest.TestCase):
    def test_a_cancelled_reported_only_job_passes_with_a_warning(self):
        code, text = check({"dist": {"result": "cancelled"}, "store": {"result": "skipped"}},
                           [{"name": LOST, "conclusion": "cancelled"}, {"name": OTHER, "conclusion": "success"}])
        self.assertEqual(0, code)
        self.assertIn(f"::warning::{LOST}: cancelled (reported, not required)", text)
        self.assertNotIn("::error::", text)

    def test_a_failed_suite_fails_and_a_skipped_one_only_without_skipped_passes(self):
        code, text = check({"console": {"result": "failure"}}, [])
        self.assertEqual(1, code)
        self.assertIn("::error::Failed or cancelled: console", text)
        self.assertEqual(0, check({"dist": {"result": "skipped"}}, [])[0])
        self.assertEqual(1, check({"dist": {"result": "skipped"}}, [], skipped_passes=False)[0])

    def test_a_reported_only_job_blocks_when_the_run_has_no_id(self):
        self.assertEqual(1, check({"dist": {"result": "failure"}}, [{"name": LOST, "conclusion": "failure"}], run_id="")[0])


class WorkflowTests(unittest.TestCase):
    def test_the_pull_request_summary_job_uses_the_script_and_can_list_jobs(self):
        with open(os.path.join(REPO, ".github", "workflows", "pull-request.yml"), encoding="utf-8") as f:
            text = f.read()
        done = text[text.index("\n  done:\n"):]
        self.assertIn("python3 -I scripts/ci_required.py check --needs \"$RESULTS\" --skipped-passes", done)
        self.assertIn("actions: read", done)
        self.assertIn("GH_TOKEN: ${{ github.token }}", done)

    def test_each_reported_only_suite_is_a_suite_of_both_runs(self):
        for name in ("pull-request.yml", "promotion.yml"):
            with open(os.path.join(REPO, ".github", "workflows", name), encoding="utf-8") as f:
                text = f.read()
            for key in ci_required.REPORTED_ONLY:
                self.assertIn(f"\n  {key}:\n", text, name)


if __name__ == "__main__":
    unittest.main()
