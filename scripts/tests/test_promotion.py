import datetime
import io
import json
import os
import pathlib
import re
import shutil
import subprocess
import sys
import tempfile
import types
import threading
import time
import unittest
import unittest.mock
import zipfile

sys.path.insert(0, os.path.join(os.path.dirname(__file__), ".."))
sys.path.insert(0, os.path.dirname(__file__))
import affected  # noqa: E402
import ci_required  # noqa: E402
import promotion  # noqa: E402
from gitenv import clean_env  # noqa: E402

REPO = os.path.abspath(os.path.join(os.path.dirname(__file__), "..", ".."))
WORKFLOWS = os.path.join(REPO, ".github", "workflows")
RELEASE_GUARD = pathlib.Path(REPO, ".github", "actions", "release-guard", "action.yml")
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

    def __init__(self, artifacts=(), archives=None, jobs=(), green=(), started_on_dev=(), push_runs=None, dev_push_runs=()):
        self.artifacts, self.archives, self.jobs, self.green, self.calls = list(artifacts), archives or {}, list(jobs), set(green), []
        self.started_on_dev, self.push_runs, self.dev_push_runs = set(started_on_dev), push_runs or {}, list(dev_push_runs)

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
            runs = [{"head_branch": "test"}] if sha in self.green else []
            runs += [{"head_branch": "dev"}] if sha in self.started_on_dev else []
            return {"total_count": len(runs), "workflow_runs": runs}
        if "/workflows/pull-request.yml/runs?" in path and "head_sha=" not in path:
            assert "event=push" in path and "branch=dev" in path, path
            return {"workflow_runs": self.dev_push_runs}
        if "/workflows/pull-request.yml/runs?" in path:
            assert "event=push" in path, path
            return {"workflow_runs": self.push_runs.get(re.search(r"head_sha=(\w+)", path).group(1), [])}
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

    def test_the_reports_are_downloaded_a_few_at_a_time_and_counted_in_order(self):
        artifacts = [artifact(i, f"retry-report-job-{i}", "2026-12-01T10:00:00Z") for i in range(1, 21)]
        gh = FakeGitHub(artifacts=artifacts, archives={i: zipped(report(f"job-{i}", "2026-12-01T10:00:00Z", [test_entry(f"T{i}", "flaky")]))
                                                       for i in range(1, 21)})
        lock, running, most = threading.Lock(), [0], [0]

        def download(path):
            with lock:
                running[0] += 1
                most[0] = max(most[0], running[0])
            time.sleep(0.05)
            with lock:
                running[0] -= 1
            return gh.download(path)

        rows, count = promotion.retried_rows("o/r", 7, NOW, gh.get, download)
        self.assertEqual(20, count)
        self.assertEqual({f"T{i}" for i in range(1, 21)}, {r["test"] for r in rows})
        self.assertGreater(most[0], 1, "the downloads ran one at a time")
        self.assertLessEqual(most[0], promotion.REPORT_DOWNLOADS)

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
        code, text = self.run_report({"console": {"result": "success"}, "sync": {"result": "success"}}, gh)
        self.assertEqual(0, code)
        self.assertIn("Tier 3 is green", text)
        self.assertIn("| Flaky.Test |", text)

    def test_a_red_run_fails_and_names_the_suites_and_their_failed_jobs(self):
        gh = FakeGitHub(jobs=[{"name": "console / servers", "conclusion": "failure"}, {"name": "console / dotnet", "conclusion": "success"},
                              {"name": "sync / dotnet-integration", "conclusion": "cancelled"}])
        code, text = self.run_report({"console": {"result": "failure"}, "sync": {"result": "cancelled"}, "store": {"result": "success"},
                                      "dist": {"result": "skipped"}}, gh)
        self.assertEqual(1, code)
        self.assertIn("::error::DbDataKit CI (the console): failure", text)
        self.assertIn("::error::DbDataSync CI: cancelled", text)
        self.assertIn("::error::Distribution files: skipped", text)
        self.assertNotIn("DbDataStore CI", text)
        self.assertIn("- console / servers", text)
        self.assertIn("- sync / dotnet-integration", text)
        self.assertNotIn("console / dotnet\n", text)
        self.assertIn("No test was retried", text)

    # REPORTED_ONLY names no job today: these tests give it one, a Windows job of the distribution files whose runner is lost at times
    @unittest.mock.patch.dict(ci_required.REPORTED_ONLY, {"dist": ("windows install",)})
    def test_a_failed_reported_only_job_alone_is_a_warning_and_the_run_stays_green(self):
        gh = FakeGitHub(jobs=[{"name": "dist / windows install", "conclusion": "cancelled"},
                              {"name": "dist / linux install", "conclusion": "success"}])
        code, text = self.run_report({"dist": {"result": "failure"}, "sync": {"result": "success"}}, gh)
        self.assertEqual(0, code)
        self.assertIn("Tier 3 is green", text)
        self.assertIn("::warning::Distribution files / windows install: failure (reported, not required)", text)
        self.assertIn("### Reported, not required", text)

    @unittest.mock.patch.dict(ci_required.REPORTED_ONLY, {"dist": ("windows install",)})
    def test_a_failed_job_of_the_same_suite_that_is_not_listed_makes_the_run_red(self):
        gh = FakeGitHub(jobs=[{"name": "dist / windows install", "conclusion": "cancelled"},
                              {"name": "dist / linux install", "conclusion": "failure"}])
        code, text = self.run_report({"dist": {"result": "failure"}}, gh)
        self.assertEqual(1, code)
        self.assertIn("::error::Distribution files: failure", text)

FLAKES = """# Known flaky tests

| Test | Signature of the failure | First seen | Fix |
| --- | --- | --- | --- |
| Runner `SchedulerTests.A_loop_that_stalled(Sqlite)`, Windows | `TimeoutException` | 2026-11-26 | cause not found |
| `DataChangeNotifierTests.The_call_is_signed` | `ArgumentOutOfRangeException` | 2026-11-24 | fix merged (#492) |
| Console `ConsoleDeployTests.A_build_is_staged`, Windows | `(1, null)` | 2026-12-04 | fix task: CI-38 |
| Build `ApplyConformanceTests` whose hooks pause: `A_plan_run_with_parallel_3...` | pause ends early | 2026-12-04 | fix merged (CI-40) |
"""


class FlakeListTests(unittest.TestCase):
    def test_a_retried_test_is_marked_by_whether_the_list_names_its_method(self):
        rows = [{"test": "DbDataKit.Runner.Tests.SchedulerTests.A_loop_that_stalled(engine: \"Sqlite\")", "suite": "s", "flaky": 1, "failed": 0,
                 "where": {"w"}, "last": "2026-12-01", "last_run": "", "first_failure": "x"},
                {"test": "A.B.Never_seen_before", "suite": "s", "flaky": 1, "failed": 0, "where": {"w"}, "last": "2026-12-01", "last_run": "",
                 "first_failure": "x"}]
        text = "\n".join(promotion.retried_markdown(rows, 1, 7, FLAKES))
        self.assertIn("On the flake list", text)
        self.assertRegex(text, r"A_loop_that_stalled.* yes \|")
        self.assertRegex(text, r"Never_seen_before.* \*\*no\*\* \|")
        self.assertTrue(promotion.on_flake_list("Build.ApplyConformanceTests.A_plan_run_with_parallel_3_ends_with_the_same_data", FLAKES))
        self.assertNotIn("On the flake list", "\n".join(promotion.retried_markdown(rows, 1, 7)))

    def test_the_entries_without_a_merged_fix_are_listed_newest_first(self):
        text = "\n".join(promotion.flakes_markdown(FLAKES))
        self.assertIn("lists 4 flaky test(s); 2 without a merged fix:", text)
        self.assertNotIn("DataChangeNotifierTests", text)
        self.assertLess(text.index("ConsoleDeployTests"), text.index("SchedulerTests"))

    def test_the_report_carries_the_flake_list(self):
        folder = tempfile.mkdtemp()
        self.addCleanup(shutil.rmtree, folder, True)
        path = os.path.join(folder, "ci-flakes.md")
        with open(path, "w", encoding="utf-8") as f:
            f.write(FLAKES)
        args = type("Args", (), {"needs": json.dumps({"console": {"result": "success"}}), "run_id": "42", "repo": "o/r", "days": 7, "flakes": path})
        out = io.StringIO()
        self.assertEqual(0, promotion.command_report(args, FakeGitHub().get, FakeGitHub().download, NOW, out))
        self.assertIn("### The flake list", out.getvalue())
        self.assertIn("ConsoleDeployTests.A_build_is_staged", out.getvalue())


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

    def test_the_fast_forward_is_a_plain_push_to_main_only_from_test(self):
        text = workflow("promotion.yml")
        self.assertIn("  DEV: dev\n  TEST: test\n  TARGET: main\n", text)
        self.assertIn('git push origin "$commit:refs/heads/$TARGET"', text)
        self.assertIn('if [ "$GITHUB_REF" != "refs/heads/$TEST" ]; then dry=', text)
        self.assertNotIn("--force", text)

    def test_the_promote_job_decides_with_the_script(self):
        job = jobs_of(workflow("promotion.yml"))["promote"]
        self.assertIn('python3 -I scripts/promotion.py promote --sha "$SHA" --target-ref "origin/$TARGET"', job)
        self.assertNotIn("merge", job)

    def test_the_start_job_moves_test_to_dev_by_the_script_and_starts_tier_3_on_test(self):
        jobs = jobs_of(workflow("promotion.yml"))
        start = jobs["start"]
        self.assertIn("if: ${{ github.event_name == 'schedule' || github.ref_name == 'dev' }}", start)
        self.assertIn('python3 -I scripts/promotion.py pick --dev-ref "origin/$DEV" --test-ref "origin/$TEST"', start)
        self.assertIn('git push origin "$commit:refs/heads/$TEST"', start)
        self.assertIn('-f ref="$TEST"', start)
        for key, text in jobs.items():
            if key != "start":
                with self.subTest(job=key):
                    self.assertIn("github.ref_name != 'dev'", text if key != "promote" else jobs["report"])

    def test_a_push_to_dev_starts_the_pull_request_workflow_and_no_suite_of_its_own(self):
        self.assertRegex(workflow(promotion.PUSH_WORKFLOW), r"(?m)^  push:\n    branches: \[dev\]\n")
        self.assertIn(f"    name: {promotion.PUSH_PASSED_JOB}\n", workflow(promotion.PUSH_WORKFLOW))
        for suite in list(affected.SUITES.values()):
            with self.subTest(workflow=suite.workflow):
                self.assertNotRegex(workflow(suite.workflow), r"(?m)^  push:", suite.workflow)
        self.assertNotRegex(workflow("planning-wip.yml"), r"(?m)^  push:")

    def test_the_shared_suite_builds_and_tests_when_it_is_not_narrowed_to_the_affected_projects(self):
        # the step that counts the job's projects runs on every event (no `if`), so a push, which tests the whole solution, never reads an
        # empty count and skips its build
        text = workflow("_shared.yml")
        self.assertIn("      - name: Choose this job's part of the projects\n        id: pick\n        shell: bash\n", text)
        self.assertIn("SOURCE: ${{ inputs.affected-only && 'Shared/affected.slnf' || 'Shared/DbDataKit.Shared.slnx' }}", text)
        for step, output in (("Restore", "count"), ("Build", "count"), ("Test", "tests")):
            with self.subTest(step=step):
                self.assertIn(f"      - name: {step}\n        if: ${{{{ steps.pick.outputs.{output} != '0' }}}}\n", text)

    def test_build_conformance_is_no_longer_scheduled(self):
        self.assertNotIn("schedule:", workflow("dbdatabuild-conformance-full.yml"))
        self.assertIn("schedule:", workflow("promotion.yml"))

    def test_the_planning_check_runs_on_every_pull_request(self):
        self.assertIn("  wip:\n    uses: ./.github/workflows/planning-wip.yml", workflow("pull-request.yml"))

    def test_every_release_workflow_gates_a_stable_release_on_tier_3(self):
        for name in sorted(os.listdir(WORKFLOWS)):
            if not name.endswith("-release.yml"):
                continue
            with self.subTest(workflow=name):
                text = workflow(name)
                if "uses: ./.github/actions/release-guard\n" in text:
                    # the shared guard gates it, given the release's beta, snapshot and dry_run
                    for given in ("beta: ${{ inputs.beta }}", "snapshot: ${{ inputs.snapshot }}", "dry-run: ${{ inputs.dry_run }}"):
                        self.assertIn(given, text)
                    text = RELEASE_GUARD.read_text(encoding="utf-8")
                    self.assertIn("scripts/promotion.py require-green", text)
                    self.assertIn("if: ${{ inputs.dry-run != 'true' && inputs.snapshot != 'true' && inputs.beta != 'true' }}\n", text)
                    continue
                self.assertIn("scripts/promotion.py require-green", text)
                self.assertIn("if: ${{ !inputs.dry_run && !inputs.snapshot && !inputs.beta }}\n", text)

    def test_a_push_is_read_as_the_pull_request_of_the_commits_it_brought(self):
        text = workflow(promotion.PUSH_WORKFLOW)
        self.assertIn('base="$BEFORE"', text)
        self.assertIn("LABELS=ci:full", text)   # nothing to compare with: everything runs
        self.assertIn('python3 -I scripts/affected.py --base "$base" --labels "$LABELS" --github-output', text)
        self.assertNotIn("PUSH_AFFECTED", workflow("_changes.yml"))

IDENTITY = {"GIT_AUTHOR_NAME": "t", "GIT_AUTHOR_EMAIL": "t@t", "GIT_COMMITTER_NAME": "t", "GIT_COMMITTER_EMAIL": "t@t"}


class PromoteTests(unittest.TestCase):
    """How `main` takes the tested commit, in a repository of the test's own: `test` holds the tested commit, `main` is where it was, and the
    script runs with `main` as the target ref, as the workflow's job does."""

    def setUp(self):
        self.tmp = tempfile.TemporaryDirectory()
        self.repo = self.tmp.name
        self.git("init", "-q", "-b", "main")
        self.write("src/app.cs", "one\n")
        self.git("add", "-A")
        self.git("commit", "-q", "-m", "base")
        self.git("checkout", "-q", "-b", "test")
        self.write("src/app.cs", "two\n")
        self.sha = self.commit("dev: code")
        self.env = unittest.mock.patch.dict(os.environ, clean_env(IDENTITY), clear=True)
        self.env.start()
        os.environ.pop("GITHUB_STEP_SUMMARY", None)
        os.environ.pop("GITHUB_ACTIONS", None)
        self.cwd0 = os.getcwd()
        os.chdir(self.repo)

    def tearDown(self):
        os.chdir(self.cwd0)
        self.env.stop()
        self.tmp.cleanup()

    def git(self, *args):
        result = subprocess.run(["git", *args], cwd=self.repo, capture_output=True, text=True, env=clean_env(IDENTITY))
        self.assertEqual(0, result.returncode, result.stderr)
        return result.stdout.strip()

    def write(self, name, text):
        path = os.path.join(self.repo, name)
        os.makedirs(os.path.dirname(path), exist_ok=True)
        with open(path, "w", encoding="utf-8") as f:
            f.write(text)

    def commit(self, message):
        self.git("add", "-A")
        self.git("commit", "-q", "-m", message)
        return self.git("rev-parse", "HEAD")

    def plan(self):
        return promotion.plan_promotion(self.sha, "main")

    def test_main_behind_the_tested_commit_is_fast_forwarded(self):
        action, commit, lines = self.plan()
        self.assertEqual(("fast-forward", self.sha), (action, commit), lines)
        self.assertIn("1 commits", lines[0])

    def test_main_that_already_contains_the_tested_commit_takes_nothing(self):
        self.git("branch", "-f", "main", self.sha)
        action, commit, lines = self.plan()
        self.assertEqual("current", action, lines)
        self.assertIn("nothing to push", lines[0])

    def test_a_commit_pushed_to_main_from_outside_is_refused_and_named_even_planning(self):
        self.git("checkout", "-q", "main")
        self.write("planning/CI.md", "a row\n")
        stray = self.commit("planning pushed to main")
        self.git("checkout", "-q", "test")
        action, commit, lines = self.plan()
        self.assertEqual(("refuse", None), (action, commit), lines)
        self.assertIn("has 1 commit(s) that", lines[0])
        self.assertIn(f"  {stray[:12]} planning pushed to main", lines)

    def test_the_command_writes_the_action_and_commit_and_fails_only_on_a_refusal(self):
        result = os.path.join(self.repo, ".git", "result.txt")
        args = types.SimpleNamespace(sha=self.sha, target_ref="main", target="main", result=result)
        out = io.StringIO()
        self.assertEqual(0, promotion.command_promote(args, out=out), out.getvalue())
        with open(result, encoding="utf-8") as f:
            self.assertEqual(f"fast-forward {self.sha}\n", f.read())
        self.git("checkout", "-q", "main")
        self.write("src/b.cs", "b\n")
        self.commit("code")
        out = io.StringIO()
        self.assertEqual(1, promotion.command_promote(args, out=out))
        with open(result, encoding="utf-8") as f:
            self.assertEqual("refuse -\n", f.read())
        self.assertIn("cannot be fast-forwarded", out.getvalue())


class PickTests(PromoteTests):
    """Which commit of `dev` `test` takes: `test` at the base, `dev` with commits after it (first parents), some of them green."""

    def setUp(self):
        super().setUp()
        self.git("checkout", "-q", "-b", "dev", "main")
        self.git("branch", "-f", "test", "main")
        self.c1 = self.commit_file("one", "c1")
        self.git("checkout", "-q", "-b", "side", "main")
        self.commit_file("side", "side work")
        self.git("checkout", "-q", "dev")
        self.git("merge", "-q", "--no-ff", "-m", "c2: merge side", "side")
        self.c2 = self.git("rev-parse", "HEAD")
        self.c3 = self.commit_file("three", "c3")

    def commit_file(self, name, message):
        self.write(f"src/{name}.cs", name + "\n")
        return self.commit(message)

    def pick(self, green):
        return promotion.pick_commit("dev", "test", lambda c: (c in green, "green" if c in green else "red"))

    def test_the_newest_green_commit_of_dev_is_taken(self):
        commit, lines = self.pick({self.c1, self.c2})
        self.assertEqual(self.c2, commit, lines)
        self.assertIn(f"  {self.c3[:12]} c3: red", lines)

    def test_no_green_commit_takes_nothing(self):
        commit, lines = self.pick(set())
        self.assertIsNone(commit)
        self.assertIn("No commit of dev since test", lines[0])
        self.assertEqual(3, len(lines) - 1, "c3, the merge c2 and c1 are looked at; the side commit is not a first parent")

    def test_commits_test_already_holds_are_not_looked_at(self):
        self.git("branch", "-f", "test", self.c2)
        commit, lines = self.pick({self.c1, self.c2})
        self.assertIsNone(commit, lines)
        self.git("branch", "-f", "test", self.c3)
        commit, lines = self.pick({self.c3})
        self.assertIsNone(commit)
        self.assertIn("already holds the head of dev", lines[0])

    def test_a_test_that_dev_does_not_contain_is_refused(self):
        self.git("checkout", "-q", "test")
        self.commit_file("stray", "pushed to test")
        self.git("checkout", "-q", "dev")
        commit, lines = self.pick({self.c3})
        self.assertIsNone(commit)
        self.assertIn("cannot be fast-forwarded", lines[0])

    def test_test_at_a_merged_main_takes_only_descendants_of_it(self):
        # test starts at main, which dev took in by a merge: the commits of dev before that merge are not descendants of test
        self.git("checkout", "-q", "-b", "planning", "main")
        on_main = self.commit_file("planning", "planning on main")
        self.git("branch", "-f", "test", on_main)
        self.git("checkout", "-q", "dev")
        self.git("merge", "-q", "--no-ff", "-m", "merge main into dev", on_main)
        merged = self.git("rev-parse", "HEAD")
        commit, lines = self.pick({self.c3, self.c2})
        self.assertIsNone(commit, lines)
        self.assertEqual(1, len(lines) - 1, lines)
        commit, _ = self.pick({merged})
        self.assertEqual(merged, commit)


class PushRunsTests(unittest.TestCase):
    def run_of(self, conclusion="success", status="completed", branch="dev", created="2026-12-15T10:00:00Z", ident=1):
        return {"status": status, "conclusion": conclusion, "head_branch": branch, "created_at": created, "id": ident}

    def green(self, runs, done="success"):
        jobs = [{"name": "checks / Repository checks", "conclusion": "success"}]
        if done is not None:
            jobs.append({"name": promotion.PUSH_PASSED_JOB, "conclusion": done})
        gh = FakeGitHub(push_runs={"abc": runs}, jobs=jobs)
        return promotion.push_runs_green("o/r", "abc", get=gh.get)

    def test_green_is_the_summary_job_of_the_push_run(self):
        self.assertEqual((True, "its Pull request run passed"), self.green([self.run_of()]))
        # the run's own conclusion is not read: a job the summary only reports may fail and leave the run red
        self.assertTrue(self.green([self.run_of("failure")])[0])
        self.assertEqual((False, f"its job '{promotion.PUSH_PASSED_JOB}' ended in failure"), self.green([self.run_of("failure")], "failure"))
        self.assertEqual((False, f"its Pull request run has no job '{promotion.PUSH_PASSED_JOB}'"), self.green([self.run_of()], None))

    def test_a_missing_or_unfinished_run_is_not_green(self):
        self.assertEqual((False, "no Pull request run of its push"), self.green([]))
        self.assertEqual((False, "no Pull request run of its push"), self.green([self.run_of(branch="feature")]))
        self.assertEqual((False, "its Pull request run is not finished"), self.green([self.run_of(None, "in_progress")]))

    def test_a_cancelled_run_is_not_green_and_says_why(self):
        green, reason = self.green([self.run_of("cancelled")])
        self.assertFalse(green)
        self.assertIn("was cancelled", reason)

    def test_the_newest_run_counts(self):
        runs = [self.run_of(None, "queued", created="2026-12-15T11:00:00Z"), self.run_of(created="2026-12-15T09:00:00Z")]
        self.assertEqual((False, "its Pull request run is not finished"), self.green(runs))


class GateDevRunsTests(unittest.TestCase):
    def test_a_promotion_run_on_dev_tests_nothing_and_does_not_count(self):
        self.assertFalse(promotion.promotion_green("o/r", "c1", FakeGitHub(started_on_dev={"c1"}).get))
        self.assertTrue(promotion.promotion_green("o/r", "c1", FakeGitHub(green={"c1"}).get))



class PushConcurrency(unittest.TestCase):
    def test_the_pushes_to_dev_share_one_group_and_cancel_no_running_run(self):
        # One push run at a time, and GitHub keeps only the newest waiting one: a burst of merges costs two runs, not one each.
        text = workflow(promotion.PUSH_WORKFLOW)
        block = text.split("\nconcurrency:\n", 1)[1].split("\n\n", 1)[0]
        self.assertIn("group: pull-request-${{ github.ref }}", block)
        self.assertIn("cancel-in-progress: ${{ github.event_name == 'pull_request' }}", block)
        self.assertNotIn("run_id", block)

    def test_a_called_suite_never_shares_its_callers_group(self):
        # A called workflow whose group equals its caller's waits on its own caller; each suite's group is its own name and, outside a pull
        # request, its own run, so a call from a push to dev or from Promotion never waits on another run's group either.
        names = ["planning-wip.yml", "repo-checks.yml"] + [suite.workflow for suite in affected.SUITES.values()]
        for name in sorted(set(names)):
            groups = re.findall(r"^\s*group:\s*(.+)$", workflow(name), re.M)
            self.assertEqual(1, len(groups), name)
            self.assertFalse(groups[0].startswith("pull-request-"), name)
            self.assertFalse(groups[0].startswith("promotion-"), name)
            self.assertIn("github.run_id", groups[0], name)

    def test_the_push_run_compares_with_the_last_push_that_was_not_cancelled(self):
        self.assertIn("scripts/promotion.py push-base --before", workflow(promotion.PUSH_WORKFLOW))


class PushBaseTests(unittest.TestCase):
    def runs(self, *items):
        return [{"id": i, "head_sha": sha, "head_branch": "dev", "created_at": f"2026-12-24T0{i}:00:00Z", "status": "completed",
                 "conclusion": conclusion} for i, sha, conclusion in items]

    def base(self, runs, before="c3", ancestors=("c1", "c2", "c3"), run_id=9):
        gh = FakeGitHub(dev_push_runs=runs)
        return promotion.push_base("o/r", "dev", run_id, before, lambda a, b: a in ancestors, gh.get)

    def test_the_push_before_was_tested(self):
        self.assertEqual("c3", self.base(self.runs((1, "c2", "success"), (2, "c3", "failure"), (9, "c4", None)))[0])

    def test_cancelled_pushes_are_tested_by_the_next_run(self):
        commit, reason = self.base(self.runs((1, "c1", "success"), (2, "c2", "cancelled"), (3, "c3", "cancelled")))
        self.assertEqual("c1", commit)
        self.assertIn("2 push run(s) before this one were cancelled", reason)

    def test_a_run_not_on_this_line_of_dev_is_passed_over_and_none_found_gives_before(self):
        self.assertEqual("c1", self.base(self.runs((1, "c1", "success"), (2, "x", "success")))[0])
        self.assertEqual(("c3", "no earlier push run that was not cancelled was found; comparing with the commit before the push"),
                         self.base(self.runs((2, "c2", "cancelled"))))

    def test_an_unreadable_api_falls_back_to_the_commit_before_the_push(self):
        def broken(path):
            raise subprocess.CalledProcessError(1, ["gh", "api", path])
        args = types.SimpleNamespace(repo="o/r", branch="dev", run_id="9", before="c3")
        out = io.StringIO()
        with unittest.mock.patch("sys.stderr", io.StringIO()):
            self.assertEqual(0, promotion.command_push_base(args, broken, out))
        self.assertEqual("c3", out.getvalue().strip())


if __name__ == "__main__":
    unittest.main()
