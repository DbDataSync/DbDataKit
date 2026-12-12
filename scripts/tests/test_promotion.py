import datetime
import io
import json
import os
import re
import shutil
import subprocess
import sys
import tempfile
import types
import unittest
import unittest.mock
import zipfile

sys.path.insert(0, os.path.join(os.path.dirname(__file__), ".."))
sys.path.insert(0, os.path.dirname(__file__))
import affected  # noqa: E402
import promotion  # noqa: E402
from gitenv import clean_env  # noqa: E402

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
        code, text = self.run_report({"console": {"result": "success"}, "sync": {"result": "success"}}, gh)
        self.assertEqual(0, code)
        self.assertIn("Tier 3 is green", text)
        self.assertIn("| Flaky.Test |", text)

    def test_a_red_run_fails_and_names_the_suites_and_their_failed_jobs(self):
        gh = FakeGitHub(jobs=[{"name": "console / servers", "conclusion": "failure"}, {"name": "console / dotnet", "conclusion": "success"},
                              {"name": "sync / dotnet-windows", "conclusion": "cancelled"}])
        code, text = self.run_report({"console": {"result": "failure"}, "sync": {"result": "cancelled"}, "store": {"result": "success"},
                                      "dist": {"result": "skipped"}}, gh)
        self.assertEqual(1, code)
        self.assertIn("::error::DbDataKit CI (the console): failure", text)
        self.assertIn("::error::DbDataSync CI: cancelled", text)
        self.assertIn("::error::Distribution files: skipped", text)
        self.assertNotIn("DbDataStore CI", text)
        self.assertIn("- console / servers", text)
        self.assertIn("- sync / dotnet-windows", text)
        self.assertNotIn("console / dotnet\n", text)
        self.assertIn("No test was retried", text)

    def test_a_failed_wslc_job_alone_is_a_warning_and_the_run_stays_green(self):
        gh = FakeGitHub(jobs=[{"name": "sandbox-wslc / wslc on Windows Server 2025", "conclusion": "cancelled"},
                              {"name": "sandbox-wslc / The container spike on wslc (no domain)", "conclusion": "success"}])
        code, text = self.run_report({"sandbox-wslc": {"result": "failure"}, "sync": {"result": "success"}}, gh)
        self.assertEqual(0, code)
        self.assertIn("Tier 3 is green", text)
        self.assertIn("::warning::Sandbox wslc check / wslc on Windows Server 2025: failure (reported, not required)", text)
        self.assertIn("### Reported, not required", text)

    def test_a_failed_spike_job_makes_the_run_red(self):
        gh = FakeGitHub(jobs=[{"name": "sandbox-wslc / wslc on Windows Server 2025", "conclusion": "cancelled"},
                              {"name": "sandbox-wslc / The container spike on wslc (no domain)", "conclusion": "failure"}])
        code, text = self.run_report({"sandbox-wslc": {"result": "failure"}}, gh)
        self.assertEqual(1, code)
        self.assertIn("::error::Sandbox wslc check: failure", text)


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

    def test_the_fast_forward_is_a_plain_push_to_main_only_from_next(self):
        text = workflow("promotion.yml")
        self.assertIn("  TARGET: main\n", text)
        self.assertIn('git push origin "$commit:refs/heads/$TARGET"', text)
        self.assertIn('if [ "$GITHUB_REF" != "refs/heads/next" ] && [ "$TARGET" = "main" ]', text)
        self.assertNotIn("--force", text)

    def test_the_promote_job_decides_with_the_script_and_brings_a_merge_into_next(self):
        job = jobs_of(workflow("promotion.yml"))["promote"]
        self.assertIn('python3 -I scripts/promotion.py promote --sha "$SHA" --target-ref "origin/$TARGET"', job)
        self.assertIn('echo "pushed=$action" >> "$GITHUB_OUTPUT"', job)
        self.assertIn("if: ${{ steps.move.outputs.pushed == 'merge' }}", job)
        self.assertIn("run: python3 -I scripts/merge_main_into_next.py --apply", job)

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

IDENTITY = {"GIT_AUTHOR_NAME": "t", "GIT_AUTHOR_EMAIL": "t@t", "GIT_COMMITTER_NAME": "t", "GIT_COMMITTER_EMAIL": "t@t"}


class PromoteTests(unittest.TestCase):
    """How `main` takes the tested commit, in a repository of the test's own: `base` is where `next` and `main` part, `next` holds the tested
    commit, and the script runs with the checkout at `next` and `main` as the target ref, as the workflow's job does."""

    def setUp(self):
        self.tmp = tempfile.TemporaryDirectory()
        self.repo = self.tmp.name
        self.git("init", "-q", "-b", "main")
        self.write("src/app.cs", "one\n")
        self.write("planning/CI.md", "# CI\n\nline one\n")
        self.git("add", "-A")
        self.git("commit", "-q", "-m", "base")
        self.git("checkout", "-q", "-b", "next")
        self.write("src/app.cs", "two\n")
        self.sha = self.commit("next: code")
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

    def on_main(self, name, text, message):
        self.git("checkout", "-q", "main")
        self.write(name, text)
        sha = self.commit(message)
        self.git("checkout", "-q", "next")
        return sha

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

    def test_planning_and_docs_pushed_to_main_during_the_run_are_merged_with_the_tested_commit(self):
        planning = self.on_main("planning/CI.md", "# CI\n\nline one\nline two\n", "planning: a row")
        docs = self.on_main("docs/ci-lessons.md", "lessons\n", "docs: a lesson")
        readme = self.on_main("DbDataKit/README.md", "readme\n", "a README")
        action, merge, lines = self.plan()
        self.assertEqual("merge", action, lines)
        self.assertEqual(f"{self.sha} {readme}", self.git("log", "-1", "--format=%P", merge), "the tested commit is the first parent, main the second")
        self.assertEqual(["DbDataKit/README.md", "docs/ci-lessons.md", "planning/CI.md"],
                         sorted(self.git("diff", "--name-only", self.sha, merge).splitlines()), "the merge adds only main's planning and docs")
        self.assertEqual("two\n", self.git("show", f"{merge}:src/app.cs") + "\n", "the code is the tested code")
        text = "\n".join(lines)
        self.assertIn("3 commit(s) that the tested commit", text)
        for sha, subject in ((planning, "planning: a row"), (docs, "docs: a lesson"), (readme, "a README")):
            self.assertIn(f"  {sha[:12]} {subject}", text)

    def test_a_code_commit_on_main_is_refused_and_named(self):
        self.on_main("planning/CI.md", "# CI\n\nline one\nline two\n", "planning: a row")
        code = self.on_main("src/other.cs", "x\n", "code straight to main")
        before = self.git("rev-parse", "HEAD")
        action, commit, lines = self.plan()
        self.assertEqual(("refuse", None), (action, commit), lines)
        text = "\n".join(lines)
        self.assertIn("has commits that the tested commit", lines[0])
        self.assertIn("1 of them change code", lines[0])
        self.assertIn(f"  {code[:12]} code straight to main\n      changes code: src/other.cs", text)
        self.assertEqual(before, self.git("rev-parse", "HEAD"), "a refusal makes no commit")

    def test_planning_that_conflicts_with_the_tested_commit_is_refused_naming_the_file(self):
        self.write("planning/CI.md", "# CI\n\nline one, as next has it\n")
        self.sha = self.commit("next: planning")
        self.on_main("planning/CI.md", "# CI\n\nline one, as main has it\n", "planning: the same line")
        action, commit, lines = self.plan()
        self.assertEqual(("refuse", None), (action, commit), lines)
        self.assertIn("conflicts in 1 file(s)", lines[0])
        self.assertIn("  conflict: planning/CI.md", lines)
        self.assertEqual("", self.git("status", "--porcelain"), "the failed merge is aborted")

    def test_a_merge_commit_on_main_that_changes_code_is_refused_by_the_tree_of_the_result(self):
        self.on_main("planning/CI.md", "# CI\n\nline one\nline two\n", "planning: a row")
        self.git("checkout", "-q", "-b", "side", "main~1")
        self.write("docs/side.md", "side\n")
        side = self.commit("docs: side")
        self.git("checkout", "-q", "main")
        self.git("merge", "-q", "--no-ff", "--no-commit", side)
        self.write("src/evil.cs", "added in a merge\n")
        self.commit("merge side, changing code on the way")
        self.git("checkout", "-q", "next")
        action, commit, lines = self.plan()
        self.assertEqual(("refuse", None), (action, commit), lines)
        self.assertIn("changes code the run did not test", lines[0])
        self.assertIn("  changes code: src/evil.cs", lines)

    def test_the_command_writes_the_action_and_commit_and_fails_only_on_a_refusal(self):
        result = os.path.join(self.repo, ".git", "result.txt")
        args = types.SimpleNamespace(sha=self.sha, target_ref="main", target="main", result=result)
        self.on_main("docs/a.md", "a\n", "docs")
        out = io.StringIO()
        self.assertEqual(0, promotion.command_promote(args, out=out), out.getvalue())
        with open(result, encoding="utf-8") as f:
            action, commit = f.read().split()
        self.assertEqual("merge", action)
        self.assertEqual(self.git("rev-parse", "HEAD"), commit)
        self.git("checkout", "-q", "next")
        self.on_main("src/b.cs", "b\n", "code")
        out = io.StringIO()
        self.assertEqual(1, promotion.command_promote(args, out=out))
        with open(result, encoding="utf-8") as f:
            self.assertEqual("refuse -\n", f.read())
        self.assertIn("change code", out.getvalue())


if __name__ == "__main__":
    unittest.main()
