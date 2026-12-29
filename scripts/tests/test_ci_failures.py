import contextlib
import datetime
import io
import os
import shutil
import sys
import tempfile
import unittest

sys.path.insert(0, os.path.join(os.path.dirname(__file__), ".."))
import check_ci_failures  # noqa: E402
import ci_failures  # noqa: E402

REPO = "o/r"
NOW = datetime.datetime(2026, 12, 24, 6, 0, tzinfo=datetime.timezone.utc)
LIST = """# Open CI failures

## Open failures

| First seen | Job | Likely cause | Who fixes it | Fix |
| --- | --- | --- | --- | --- |
| 2026-12-23, test, run 300 | `console / windows-host-hyperv` | not known yet | unassigned | none yet |
"""
FLAKES = """# Known flaky tests

| Test | Signature of the failure | First seen | Fix |
| --- | --- | --- | --- |
| `sandbox-wslc / wslc on Windows Server 2025`, step "Check" | hangs (PR #670, run 50257873974, job 155018748300) | 2026-12-18 | none yet |
| `SuiteTrustTests.Two_peers_accept...` | chain building error (run 400, job 4003) | 2026-12-23 | fix merged |
"""


def run(ident, branch, event, conclusion, created, sha=None):
    return {"id": ident, "head_branch": branch, "head_sha": sha or f"{ident:040d}", "event": event, "status": "completed",
            "conclusion": conclusion, "created_at": created,
            "updated_at": (ci_failures.promotion.parse_time(created) + datetime.timedelta(minutes=10)).strftime("%Y-%m-%dT%H:%M:%SZ"),
            "html_url": f"https://github.com/{REPO}/actions/runs/{ident}"}


def job(run_id, ident, name, conclusion):
    return {"id": ident, "run_id": run_id, "name": name, "conclusion": conclusion, "status": "completed",
            "html_url": f"https://github.com/{REPO}/actions/runs/{run_id}/job/{ident}"}


def recorded():
    """The answers of the GitHub API for the runs of one night, trimmed to the fields the script reads, by path."""
    pr = f"repos/{REPO}/actions/workflows/pull-request.yml/runs?branch=dev&status=completed&event=push&per_page=100&page="
    tier = f"repos/{REPO}/actions/workflows/promotion.yml/runs?branch=test&status=completed&per_page=100&page="
    bots = f"repos/{REPO}/actions/workflows/pull-request.yml/runs?status=completed&event=pull_request&per_page=100&page="
    answers = {
        pr + "1": {"workflow_runs": [
            run(105, "dev", "push", "success", "2026-12-24T05:00:00Z"),
            run(104, "dev", "push", "failure", "2026-12-24T04:00:00Z"),       # a new failure and the summing-up job
            run(103, "dev", "push", "cancelled", "2026-12-24T03:00:00Z"),     # cancelled as a whole: not read
            run(102, "dev", "push", "startup_failure", "2026-12-24T02:00:00Z"),
            run(101, "dev", "push", "failure", "2026-12-23T12:00:00Z"),       # before --since
        ] + [run(1000 + i, "dev", "push", "success", "2026-12-23T11:00:00Z") for i in range(95)]},
        pr + "2": {"workflow_runs": [run(90, "dev", "push", "failure", "2026-12-22T10:00:00Z")]},
        tier + "1": {"workflow_runs": [
            run(301, "test", "workflow_dispatch", "failure", "2026-12-24T03:45:00Z"),
            run(302, "dev", "schedule", "failure", "2026-12-24T03:41:00Z"),   # the start on dev: not tier 5
        ]},
        bots + "1": {"workflow_runs": []},
        f"repos/{REPO}/actions/workflows/pin-updates.yml/runs?status=completed&per_page=100&page=1": {"workflow_runs": []},
        f"repos/{REPO}/actions/runs/104/jobs?filter=latest&per_page=100&page=1": {"jobs": [
            job(104, 1041, "What the change affects", "success"),
            job(104, 1042, "shared / rest", "failure"),
            job(104, 1043, "console / windows-host-hyperv", "failure"),        # named by a row of the list
            job(104, 1044, "Pull request passed", "failure"),
        ]},
        f"repos/{REPO}/actions/runs/101/jobs?filter=latest&per_page=100&page=1": {"jobs": [job(101, 1011, "shared / rest", "failure")]},
        f"repos/{REPO}/actions/runs/301/jobs?filter=latest&per_page=100&page=1": {"jobs": [
            job(301, 3011, "checks / plans", "success"),
            job(301, 3012, "sandbox-wslc / wslc on Windows Server 2025", "cancelled"),   # named by the flake list
            job(301, 3013, "shared / dbdatakit / DbDataKit (windows-latest, rest)", "failure"),
            job(301, 3014, "build / unit (ubuntu-latest)", "timed_out"),
            job(301, 3015, "Tier 3 report", "failure"),
        ]},
    }
    return answers


class Recorded:
    def __init__(self, answers):
        self.answers, self.paths = answers, []

    def __call__(self, path):
        self.paths.append(path)
        if path not in self.answers:
            raise AssertionError(f"no recorded answer for {path}")
        return self.answers[path]


class FailedJobsTheListsLack(unittest.TestCase):
    def found(self, failures=LIST, flakes=FLAKES, answers=None, since="2026-12-24T00:00:00Z", contains=None):
        get = Recorded(answers or recorded())
        api = ci_failures.status_measures.GitHub(REPO, get=get)
        return ci_failures.unnamed(api, ci_failures.promotion.parse_time(since), failures, flakes, contains), get

    def test_it_prints_the_failed_jobs_the_lists_lack_and_nothing_for_those_they_name(self):
        found, _ = self.found()
        self.assertEqual([
            (102, "dev", f"{102:040d}", "(the run)", f"https://github.com/{REPO}/actions/runs/102"),
            (301, "test", f"{301:040d}", "shared / dbdatakit / DbDataKit (windows-latest, rest)", f"https://github.com/{REPO}/actions/runs/301/job/3013"),
            (301, "test", f"{301:040d}", "build / unit (ubuntu-latest)", f"https://github.com/{REPO}/actions/runs/301/job/3014"),
            (104, "dev", f"{104:040d}", "shared / rest", f"https://github.com/{REPO}/actions/runs/104/job/1042"),
        ], found)

    def test_a_failed_dependency_pull_request_is_printed_until_a_row_of_its_branch_names_it(self):
        answers = recorded()
        key = f"repos/{REPO}/actions/workflows/pull-request.yml/runs?status=completed&event=pull_request&per_page=100&page=1"
        answers[key] = {"workflow_runs": [run(401, "pins/gvisor-20261228", "pull_request", "failure", "2026-12-24T05:30:00Z"),
                                          run(402, "backup/x-1", "pull_request", "failure", "2026-12-24T05:30:00Z")]}   # a worker's own
        answers[f"repos/{REPO}/actions/runs/401/jobs?filter=latest&per_page=100&page=1"] = {"jobs": [job(401, 4011, "shared / rest", "failure")]}
        on_the_branch = (401, "pins/gvisor-20261228", "shared / rest")
        found = lambda rows: [(f[0], f[1], f[3]) for f in self.found(failures=LIST + rows, answers=answers)[0]]
        self.assertIn(on_the_branch, found(""))
        row = "| 2026-12-24, pins/gvisor-20261228, run 401 | `shared / rest` | a test under the new runsc | unassigned | none yet |\n"
        self.assertNotIn(on_the_branch, found(row))
        # the row covers its branch alone: the same job failing on dev is still printed
        self.assertIn((104, "dev", "shared / rest"), found(row))
        self.assertEqual([], check_ci_failures.problems(LIST + row))

    def test_a_failed_run_of_pin_updates_is_printed_on_any_branch(self):
        answers = recorded()
        answers[f"repos/{REPO}/actions/workflows/pin-updates.yml/runs?status=completed&per_page=100&page=1"] = {"workflow_runs": [
            run(501, "dev", "schedule", "failure", "2026-12-24T04:37:00Z"),
            run(502, "backup/x-1", "workflow_dispatch", "failure", "2026-12-24T04:40:00Z"),
            run(503, "dev", "schedule", "success", "2026-12-24T04:41:00Z"),
            run(504, "dev", "schedule", "failure", "2026-12-23T04:37:00Z"),          # before --since
        ]}
        for ident in (501, 502):
            answers[f"repos/{REPO}/actions/runs/{ident}/jobs?filter=latest&per_page=100&page=1"] = {"jobs": [job(ident, ident * 10, "Check the pins", "failure")]}
        found, _ = self.found(answers=answers)
        self.assertEqual([(501, "dev"), (502, "backup/x-1")], [(f[0], f[1]) for f in found if f[3] == "Check the pins"])
        row = "| 2026-12-24, dev, run 501 | `Check the pins` | the secret is not set | unassigned | none yet |\n"
        self.assertNotIn("Check the pins", [f[3] for f in self.found(failures=LIST + row, answers=answers)[0]])

    def test_with_every_failed_job_named_it_prints_nothing_new(self):
        rows = "".join(f"| 2026-12-24, dev, run 104 | `{name}` | not known yet | unassigned | none yet |\n"
                       for name in ("shared / rest", "shared / dbdatakit / DbDataKit (windows-latest, rest)", "build / unit (ubuntu-latest)",
                                    "(the run)"))
        found, _ = self.found(failures=LIST + rows)
        self.assertEqual([], found)
        self.assertEqual(["nothing new"], ci_failures.lines(found))

    def test_a_job_id_in_either_list_names_that_job_only(self):
        answers = recorded()
        answers[f"repos/{REPO}/actions/runs/104/jobs?filter=latest&per_page=100&page=1"]["jobs"][1]["id"] = 157845125376
        flakes = FLAKES.replace("job 4003", "job 157845125376")
        names = [f[3] for f in self.found(flakes=flakes, answers=answers)[0]]
        self.assertNotIn("shared / rest", names)
        self.assertIn("build / unit (ubuntu-latest)", names)

    def test_a_job_a_flake_entry_names_only_beside_its_test_is_still_printed(self):
        # an entry of one test names its job for context; the job fails later for another reason (tier 5 run 51775073963)
        flakes = FLAKES + ("| `HostEndpointsTests.The_host_opens...` (Host.Tests, `shared / dbdatakit / DbDataKit (windows-latest, rest)`) "
                           "| a pipe written after it completed | 2026-12-25 | fix merged |\n")
        names = [f[3] for f in self.found(flakes=flakes)[0]]
        self.assertIn("shared / dbdatakit / DbDataKit (windows-latest, rest)", names)
        self.assertNotIn("sandbox-wslc / wslc on Windows Server 2025", names)

    def test_a_row_with_its_fix_covers_its_job_only_in_runs_of_code_without_the_fix(self):
        # the Windows log book row of tier 5 run 51775073963: its fix had merged, and the job failed again for another test
        job_name = "shared / dbdatakit / DbDataKit (windows-latest, rest)"
        row = f"| 2026-12-23, dev, run 290 | `{job_name}` | a test read a file the log held | `backup/x-1` | 97ecd0317 (#764) |\n"
        asked = []

        def contains(holds):
            def answer(fix, commit):
                asked.append((fix, commit))
                return holds
            return answer

        names = [f[3] for f in self.found(failures=LIST + row, contains=contains(True))[0]]
        self.assertIn(job_name, names)
        self.assertIn(("97ecd0317", f"{301:040d}"), asked)
        self.assertNotIn(job_name, [f[3] for f in self.found(failures=LIST + row, contains=contains(False))[0]])
        self.assertIn(job_name, [f[3] for f in self.found(failures=LIST + row, contains=contains(None))[0]])
        self.assertIn(job_name, [f[3] for f in self.found(failures=LIST + row)[0]])

    def test_git_tells_whether_a_commit_holds_a_fix(self):
        folder = tempfile.mkdtemp()
        self.addCleanup(shutil.rmtree, folder, ignore_errors=True)

        def git(*args):
            return ci_failures.subprocess.run(["git", "-C", folder, "-c", "user.name=t", "-c", "user.email=t@t", *args],
                                              check=True, capture_output=True, text=True).stdout.strip()
        git("init", "-q")
        git("commit", "-q", "--allow-empty", "-m", "one")
        fix = git("rev-parse", "HEAD")
        git("commit", "-q", "--allow-empty", "-m", "two")
        later = git("rev-parse", "HEAD")
        contains = ci_failures.git_contains(folder)
        self.assertTrue(contains(fix[:9], later))
        self.assertFalse(contains(later, fix))
        self.assertIsNone(contains("0123456789", later))

    def test_the_summing_up_job_is_printed_when_nothing_else_of_its_run_failed(self):
        answers = recorded()
        answers[f"repos/{REPO}/actions/runs/104/jobs?filter=latest&per_page=100&page=1"]["jobs"] = [
            job(104, 1044, "Pull request passed", "failure")]
        names = [(f[0], f[3]) for f in self.found(answers=answers)[0]]
        self.assertIn((104, "Pull request passed"), names)
        self.assertNotIn((301, "Tier 3 report"), names)

    def test_it_pages_until_a_page_is_older_than_since_and_never_reads_runs_that_did_not_fail(self):
        _, get = self.found(since="2026-12-23T00:00:00Z")
        self.assertIn(f"repos/{REPO}/actions/workflows/pull-request.yml/runs?branch=dev&status=completed&event=push&per_page=100&page=2", get.paths)
        self.assertTrue(all("per_page=100&page=" in p for p in get.paths), get.paths)
        read = {p.split("/runs/")[1].split("/")[0] for p in get.paths if "/jobs?" in p}
        self.assertEqual({"104", "101", "301"}, read)

    def test_main_prints_the_lines_and_reads_the_lists_of_the_checkout(self):
        root = tempfile.mkdtemp()
        self.addCleanup(shutil.rmtree, root, True)
        os.makedirs(os.path.join(root, "docs"))
        for name, text in (("ci-failures.md", LIST), ("ci-flakes.md", FLAKES)):
            with open(os.path.join(root, "docs", name), "w", encoding="utf-8") as f:
                f.write(text)
        out = io.StringIO()
        with contextlib.redirect_stdout(out):
            code = ci_failures.main(["--repo", REPO, "--hours", "6", "--root", root], get=Recorded(recorded()), now=NOW)
        self.assertEqual(0, code)
        text = out.getvalue()
        self.assertIn("since 2026-12-24T00:00:00Z", text)
        self.assertIn(f"104  dev  {'0' * 10}  shared / rest  https://github.com/{REPO}/actions/runs/104/job/1042", text)
        self.assertNotIn("windows-host-hyperv", text)

    def test_main_exits_2_when_github_cannot_be_read(self):
        def broken(path):
            raise OSError("gh not found")
        err = io.StringIO()
        with contextlib.redirect_stderr(err), contextlib.redirect_stdout(io.StringIO()):
            code = ci_failures.main(["--repo", REPO], get=broken, now=NOW)
        self.assertEqual(2, code)
        self.assertIn("gh not found", err.getvalue())


class WhenMainMoved(unittest.TestCase):
    def test_the_newest_green_tier_3_run_of_mains_commit_is_when_main_moved(self):
        path = f"repos/{REPO}/actions/workflows/promotion.yml/runs?branch=test&status=success&per_page=100&page=1"
        get = Recorded({path: {"workflow_runs": [run(9, "test", "workflow_dispatch", "success", "2026-12-23T03:42:26Z", sha="a" * 40),
                                                  run(8, "test", "workflow_dispatch", "success", "2026-12-22T21:05:45Z", sha="b" * 40)]}})
        api = ci_failures.status_measures.GitHub(REPO, get=get)
        self.assertEqual(datetime.datetime(2026, 12, 22, 21, 15, 45, tzinfo=datetime.timezone.utc), ci_failures.main_moved(api, "b" * 40))
        self.assertIsNone(ci_failures.main_moved(api, "c" * 40))


class ShapeOfTheList(unittest.TestCase):
    def test_the_list_of_the_repository_has_its_shape(self):
        root = os.path.abspath(os.path.join(os.path.dirname(__file__), "..", ".."))
        with open(os.path.join(root, "docs", "ci-failures.md"), encoding="utf-8") as f:
            self.assertEqual([], check_ci_failures.problems(f.read()))

    def test_an_empty_table_passes(self):
        self.assertEqual([], check_ci_failures.problems(LIST.split("| 2026")[0]))

    def test_each_cell_that_does_not_hold_what_its_column_asks_is_named_with_its_line(self):
        bad = LIST + "| yesterday | shared / rest |  | Ana | soon |\n| 2026-12-24, main, run 1 | `x` | y | `backup/ci-47` | 9e0b03ce2 (#720) |\n| a | b |\n"
        found = check_ci_failures.problems(bad)
        self.assertEqual([
            "docs/ci-failures.md:8: First seen is 'yesterday', not '<YYYY-MM-DD>, <dev or test, or a pins/ or dependabot/ branch>, run <run id>'",
            "docs/ci-failures.md:8: Job names no job in backticks",
            "docs/ci-failures.md:8: Likely cause is empty; write what is known, or 'not known yet'",
            "docs/ci-failures.md:8: Who fixes it is 'Ana', not 'unassigned' or a branch in backticks (`backup/<slug>-<n>`, `work/batch-<n>`)",
            "docs/ci-failures.md:8: Fix is 'soon', not 'none yet' or the fix commit",
            "docs/ci-failures.md:9: First seen is '2026-12-24, main, run 1', not '<YYYY-MM-DD>, <dev or test, or a pins/ or dependabot/ branch>, run <run id>'",
            "docs/ci-failures.md:10: 2 cells where the table has 5",
        ], found)

    def test_a_missing_section_or_other_columns_fail(self):
        self.assertEqual(["docs/ci-failures.md: no section '## Open failures' with the table of open failures"],
                         check_ci_failures.problems("# Open CI failures\n"))
        found = check_ci_failures.problems(LIST.replace("| Who fixes it |", "| Owner |"))
        self.assertEqual(["docs/ci-failures.md:5: the table's columns are not First seen | Job | Likely cause | Who fixes it | Fix"], found)

    def test_rows_give_the_jobs_the_branch_and_whether_a_fix_is_named(self):
        text = LIST + "| 2026-12-24, dev, run 7 | `a`, `b` | y | `work/batch-3` | 9e0b03ce2 (#720) |\n"
        rows = check_ci_failures.rows(text)
        self.assertEqual([(["console / windows-host-hyperv"], "test", "300", False), (["a", "b"], "dev", "7", True)],
                         [(r["jobs"], r["branch"], r["run"], r["fixed"]) for r in rows])


if __name__ == "__main__":
    unittest.main()
