import datetime
import io
import json
import os
import re
import sys
import unittest
import zipfile

sys.path.insert(0, os.path.join(os.path.dirname(__file__), ".."))
import affected  # noqa: E402
import promotion  # noqa: E402

REPO = os.path.abspath(os.path.join(os.path.dirname(__file__), "..", ".."))
WORKFLOWS = os.path.join(REPO, ".github", "workflows")
NOW = datetime.datetime(2026, 12, 2, 12, 0, tzinfo=datetime.timezone.utc)


def workflow(name):
    with open(os.path.join(WORKFLOWS, name), encoding="utf-8") as f:
        return f.read()


def jobs_of(text):
    """{job key: the job's text} of a workflow, for the two-space job layout these workflows use."""
    body = text[text.index("\njobs:\n") + len("\njobs:\n"):]
    jobs, key = {}, None
    for line in body.splitlines():
        head = re.match(r"^  ([\w-]+):\s*$", line)
        if head:
            key = head.group(1)
            jobs[key] = ""
        elif key:
            jobs[key] += line + "\n"
    return jobs


def zipped(report, name="retry-report.json"):
    buffer = io.BytesIO()
    with zipfile.ZipFile(buffer, "w") as z:
        z.writestr(name, json.dumps(report))
    return buffer.getvalue()


def report(job, date, tests, schema="retry-report/1", workflow_name="DbDataRunner CI"):
    return {"schema": schema, "workflow": workflow_name, "job": job, "date": date, "run_url": f"https://example.invalid/runs/{job}",
            "tests": tests}


def test_entry(name, result, failure="boom", suite="DbDataKit.Runner.Tests"):
    return {"suite": suite, "test": name, "runner": "xunit-v3", "result": result, "first_failure": failure}


class FakeGitHub:
    """The API answers the script reads: pages of artifacts (newest first), artifact archives, a run's jobs, Promotion runs by commit."""

    def __init__(self, artifacts=(), archives=None, jobs=(), green=()):
        self.artifacts, self.archives, self.jobs, self.green, self.calls = list(artifacts), archives or {}, list(jobs), set(green), []

    def get(self, path):
        self.calls.append(path)
        page = int(re.search(r"[?&]page=(\d+)", path).group(1)) if "&page=" in path else 1
        if "/actions/artifacts?" in path:
            return {"artifacts": self.artifacts[(page - 1) * 100:page * 100]}
        if "/jobs?" in path:
            return {"jobs": self.jobs[(page - 1) * 100:page * 100]}
        if "/workflows/promotion.yml/runs?" in path:
            sha = re.search(r"head_sha=(\w+)", path).group(1)
            self.assert_dispatched_only(path)
            return {"total_count": 1 if sha in self.green else 0}
        raise AssertionError(path)

    @staticmethod
    def assert_dispatched_only(path):
        assert "event=workflow_dispatch" in path and "status=success" in path, path

    def download(self, path):
        self.calls.append(path)
        return self.archives[int(re.search(r"artifacts/(\d+)/zip", path).group(1))]


def artifact(number, name, created):
    return {"id": number, "name": name, "created_at": created, "expired": False}


class RetriedTests(unittest.TestCase):
    def test_only_retry_reports_of_the_last_days_are_read_and_paging_stops_at_older_ones(self):
        new = [artifact(i, f"other-{i}", "2026-12-01T10:00:00Z") for i in range(1, 99)]
        new += [artifact(100, "retry-report-runner-1", "2026-11-30T10:00:00Z"), artifact(101, "retry-report-old-1", "2026-11-20T10:00:00Z")]
        new += [artifact(200 + i, "retry-report-older-1", "2026-11-10T10:00:00Z") for i in range(100)]
        gh = FakeGitHub(artifacts=new)
        found = promotion.report_artifacts("o/r", NOW - datetime.timedelta(days=7), gh.get)
        self.assertEqual([100], [a["id"] for a in found])
        self.assertEqual(2, sum("/actions/artifacts?" in c for c in gh.calls), "the third page is older than the week and is not read")

    def test_a_report_of_another_schema_or_an_archive_without_one_is_skipped(self):
        self.assertIsNone(promotion.read_report(zipped(report("x", "2026-12-01T00:00:00Z", [], schema="retry-report/3"))))
        self.assertEqual("y", promotion.read_report(zipped(report("y", "2026-12-01T00:00:00Z", [], schema="retry-report/2")))["job"])
        self.assertIsNone(promotion.read_report(zipped({"x": 1}, name="other.json")))
        self.assertEqual("x", promotion.read_report(zipped(report("x", "2026-12-01T00:00:00Z", [])))["job"])

    def test_the_same_test_in_several_reports_is_one_row_with_its_counts(self):
        rows = promotion.collect([
            report("runner-windows", "2026-11-29T10:00:00Z", [test_entry("A", "flaky", "old message")]),
            report("runner-linux", "2026-12-01T10:00:00Z", [test_entry("A", "failed", "new message"), test_entry("B", "flaky")]),
        ])
        self.assertEqual(["A", "B"], [r["test"] for r in rows])
        a = rows[0]
        self.assertEqual((1, 1), (a["flaky"], a["failed"]))
        self.assertEqual({"DbDataRunner CI / runner-windows", "DbDataRunner CI / runner-linux"}, a["where"])
        self.assertEqual("new message", a["first_failure"])
        self.assertEqual("https://example.invalid/runs/runner-linux", a["last_run"])

    def test_the_table_names_each_test_and_escapes_pipes(self):
        rows = promotion.collect([report("j", "2026-12-01T10:00:00Z", [test_entry("T(a: \"x|y\")", "flaky", "line one\nline | two")])])
        text = "\n".join(promotion.retried_markdown(rows, 1, 7))
        self.assertIn("| T(a: \"x\\|y\") | DbDataKit.Runner.Tests | 1 | 0 |", text)
        self.assertIn("line one line \\| two", text)
        self.assertIn("No test was retried", "\n".join(promotion.retried_markdown([], 0, 7)))


class ReportTests(unittest.TestCase):
    def run_report(self, needs, gh):
        args = type("Args", (), {"needs": json.dumps(needs), "run_id": "42", "repo": "o/r", "days": 7})
        out = io.StringIO()
        code = promotion.command_report(args, gh.get, gh.download, NOW, out)
        return code, out.getvalue()

    def test_a_green_run_passes_and_lists_the_retried_tests(self):
        gh = FakeGitHub(artifacts=[artifact(1, "retry-report-runner-1", "2026-12-01T10:00:00Z")],
                        archives={1: zipped(report("runner-windows", "2026-12-01T10:00:00Z", [test_entry("Flaky.Test", "flaky")]))})
        code, text = self.run_report({"kit": {"result": "success"}, "sync": {"result": "success"}}, gh)
        self.assertEqual(0, code)
        self.assertIn("Tier 3 is green", text)
        self.assertIn("| Flaky.Test |", text)

    def test_a_red_run_fails_and_names_the_suites_and_their_failed_jobs(self):
        gh = FakeGitHub(jobs=[{"name": "kit / servers", "conclusion": "failure"}, {"name": "kit / dotnet", "conclusion": "success"},
                              {"name": "sync / dotnet-windows", "conclusion": "cancelled"}])
        code, text = self.run_report({"kit": {"result": "failure"}, "sync": {"result": "cancelled"}, "store": {"result": "success"},
                                      "dist": {"result": "skipped"}}, gh)
        self.assertEqual(1, code)
        self.assertIn("::error::DbDataKit CI (the console): failure", text)
        self.assertIn("::error::DbDataSync CI: cancelled", text)
        self.assertIn("::error::Distribution files: skipped", text)
        self.assertNotIn("DbDataStore CI", text)
        self.assertIn("- kit / servers", text)
        self.assertIn("- sync / dotnet-windows", text)
        self.assertNotIn("kit / dotnet\n", text)
        self.assertIn("No test was retried", text)


class GateTests(unittest.TestCase):
    # first parents: c3 -> c2 -> c1
    PARENTS = {"c3": "c2", "c2": "c1", "c1": None}

    def gate(self, sha, green, changed, checks=True):
        gh = FakeGitHub(green=green)
        out = io.StringIO()
        code = promotion.require_green(sha, "o/r", gh.get, checks_green=lambda c: checks, changed_between=lambda a, b: changed.get((a, b), []),
                                       parent=self.PARENTS.get, out=out)
        return code, out.getvalue()

    def test_a_commit_with_its_own_green_run_is_released(self):
        code, text = self.gate("c3", {"c3"}, {})
        self.assertEqual(0, code, text)

    def test_planning_after_a_green_run_is_covered_when_its_checks_are_green(self):
        changed = {("c2", "c3"): ["planning/CI.md", "docs/ci-lessons.md"]}
        self.assertEqual(0, self.gate("c3", {"c2"}, changed)[0])
        code, text = self.gate("c3", {"c2"}, changed, checks=False)
        self.assertEqual(1, code)
        self.assertIn("no successful 'Repository checks' run", text)

    def test_a_commit_without_a_green_run_is_refused_naming_the_missing_run(self):
        code, text = self.gate("c3", {"c1"}, {("c2", "c3"): ["Shared/src/DbDataKit.Store/Store.cs"]})
        self.assertEqual(1, code)
        self.assertIn("::error::A stable release needs a green tier 3 run", text)
        self.assertIn("no successful 'Promotion' run (promotion.yml) covers c3", text)
        self.assertIn("Shared/src/DbDataKit.Store/Store.cs", text)
        self.assertIn("gh workflow run promotion.yml --ref main", text)


class WorkflowTests(unittest.TestCase):
    def test_the_promotion_run_calls_every_suite_and_builds_conformance_with_no_selection(self):
        jobs = jobs_of(workflow("promotion.yml"))
        called = {key: re.search(r"uses: \./\.github/workflows/([\w.-]+)", text).group(1) for key, text in jobs.items() if "uses: ./" in text}
        wanted = {suite.workflow for suite in affected.SUITES.values()} | {"planning-wip.yml", "dbdatabuild-conformance-full.yml"}
        self.assertEqual(wanted, set(called.values()))
        for key, text in jobs.items():
            if key in called:
                self.assertNotIn("selection", text, f"{key} must run everything")
        self.assertEqual(set(called), set(promotion.SUITES))
        needs = re.search(r"needs: \[([^\]]*)\]", jobs["report"]).group(1)
        self.assertEqual(set(called), {n.strip() for n in needs.split(",")})
        self.assertIn("needs: report", jobs["promote"])
        self.assertIn("needs.report.result == 'success'", jobs["promote"])

    def test_the_fast_forward_is_a_plain_push_to_main_only_from_next(self):
        text = workflow("promotion.yml")
        self.assertIn("  TARGET: main\n", text)
        self.assertIn('git push origin "$SHA:refs/heads/$TARGET"', text)
        self.assertIn('if [ "$GITHUB_REF" != "refs/heads/next" ] && [ "$TARGET" = "main" ]', text)
        self.assertNotIn("--force", text)

    def test_the_shared_suite_builds_and_tests_when_it_is_not_narrowed_to_the_affected_projects(self):
        text = workflow("_shared.yml")
        for step in ("Restore", "Build", "Test"):
            with self.subTest(step=step):
                self.assertIn(f"      - name: {step}\n        if: ${{{{ !inputs.affected-only || steps.pick.outputs.count != '0' }}}}\n", text)

    def test_build_conformance_is_no_longer_scheduled(self):
        self.assertNotIn("schedule:", workflow("dbdatabuild-conformance-full.yml"))
        self.assertIn("schedule:", workflow("promotion.yml"))

    def test_the_planning_check_runs_on_pull_requests_into_next_only(self):
        self.assertIn("  wip:\n    if: ${{ github.base_ref != 'main' }}\n    uses: ./.github/workflows/planning-wip.yml", workflow("pull-request.yml"))

    def test_every_release_workflow_gates_a_stable_release_on_tier_3(self):
        for name in sorted(os.listdir(WORKFLOWS)):
            if not name.endswith("-release.yml"):
                continue
            with self.subTest(workflow=name):
                text = workflow(name)
                self.assertIn("scripts/promotion.py require-green", text)
                self.assertIn("if: ${{ !inputs.dry_run && !inputs.snapshot && !inputs.beta }}\n", text)

    def test_the_push_switch_is_off_unless_the_variable_says_true_and_every_suite_names_itself(self):
        changes = workflow("_changes.yml")
        self.assertIn("PUSH_AFFECTED: ${{ vars.DBDATAKIT_CI_PUSH_AFFECTED }}", changes)
        self.assertIn('[ "$PUSH_AFFECTED" = "true" ]', changes)
        for key, suite in affected.SUITES.items():
            text = workflow(suite.workflow)
            if "_changes.yml" in text:
                with self.subTest(suite=key):
                    self.assertIn(f"      suite: {key}\n", text)


if __name__ == "__main__":
    unittest.main()
