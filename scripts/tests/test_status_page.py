import contextlib
import datetime
import io
import os
import re
import subprocess
import sys
import tempfile
import time
import unittest

sys.path.insert(0, os.path.dirname(__file__))
sys.path.insert(0, os.path.join(os.path.dirname(__file__), ".."))
import check_branches  # noqa: E402
import check_plans  # noqa: E402
import plan_status  # noqa: E402
import status_page  # noqa: E402
from gitenv import clean_env, run_git  # noqa: E402
from plan_repo import PlanRepo, git, subject, write  # noqa: E402

REPO = os.path.abspath(os.path.join(os.path.dirname(__file__), "..", ".."))
NOW = datetime.datetime(2026, 1, 9, 12, 0, tzinfo=datetime.timezone.utc)


def table(text, heading):
    """{first cell: [the other cells]} of the first table after the heading."""
    part = text.split(heading, 1)[1]
    rows = {}
    for line in part.splitlines():
        if line.startswith("|") and not line.startswith("| ---"):
            cells = [c.strip() for c in line.strip().strip("|").split("|")]
            rows[re.sub(r"\[([^\]]*)\]\([^)]*\)", r"\1", cells[0]).strip("*")] = cells[1:]
        elif rows and not line.startswith("|"):
            break
    return rows


def dated_commit(root, message, when):
    stamp = when.strftime("%Y-%m-%dT%H:%M:%S+00:00")
    subprocess.run(["git", "-C", root, "add", "-A"], check=True, capture_output=True, env=clean_env())
    subprocess.run(["git", "-C", root, "-c", "user.name=t", "-c", "user.email=t@t", "-c", "commit.gpgsign=false", "commit", "-q", "--allow-empty",
                    "-m", message], check=True, capture_output=True, env=clean_env({"GIT_COMMITTER_DATE": stamp, "GIT_AUTHOR_DATE": stamp}))


class StatusPageOfAPlanningFolder(PlanRepo, unittest.TestCase):
    def page(self, **kwargs):
        kwargs.setdefault("base", "dev")
        kwargs.setdefault("now", NOW)
        kwargs.setdefault("retried", False)
        return status_page.page(self.work, **kwargs)

    def test_a_plan_row_counts_what_plan_status_prints(self):
        ids = ("ALPHABETA-1", "ALPHABETA-3", "ALPHABETA-4", "ALPHABETA-5", "ALPHABETA-6", "ALPHABETA-7", "ALPHABETA-2")
        self.add_plan("READY", *ids)
        rows, _ = plan_status.statuses(self.work, [(i, "") for i in ids])
        expected = {s: sum(1 for r in rows if r[2] == s) for s in plan_status.STATUSES}
        cells = table(self.page(), "## Plans")["READY"]
        got = dict(zip(("tasks",) + status_page.COLUMNS, (int(c) for c in cells)))
        self.assertEqual(len(ids), got["tasks"])
        self.assertEqual(expected["merged"], got["merged"])
        self.assertEqual(expected["in progress"], got["ready"] + got["in progress"])
        self.assertEqual(expected["blocked"], got["blocked"])
        self.assertEqual(expected["not started"], got["not started"])
        self.assertEqual(expected["unknown"], got["unknown"])

    def test_a_branch_with_its_wip_file_is_in_progress_and_one_without_is_ready(self):
        self.assertEqual("ready", status_page.task_statuses(self.work, ["ALPHABETA-3"], "dev")["ALPHABETA-3"])
        git(self.work, "checkout", "-q", "-b", "backup/alphabeta-3")
        write(self.work, "planning/wip/ALPHABETA/ALPHABETA-3.md", "# ALPHABETA-3\n\nbuilt: nothing yet\n")
        self.commit("ALPHABETA-3: the wip file")
        git(self.work, "push", "-q", "origin", "backup/alphabeta-3:refs/heads/backup/alphabeta-3")
        git(self.work, "fetch", "-q", "origin")
        self.assertEqual("in progress", status_page.task_statuses(self.work, ["ALPHABETA-3"], "dev")["ALPHABETA-3"])

    def test_each_subject_shows_its_rows_by_status_and_its_open_proposals(self):
        text = subject("ALPHABETA", [(2, "none"), (3, "none"), (4, "ALPHABETA-2"), (5, "none"), (7, "none")])
        write(self.work, "planning/ALPHABETA.md", text + "### ALPHABETA-P1: a question (awaiting the owner)\n\nx\n\n### ALPHABETA-P2: another\n\nx\n")
        self.commit("Planning: two proposals")
        page = self.page()
        self.assertEqual(["queued", "5", "1", "0", "1", "3", "2"], table(page, "## Subjects")["ALPHABETA"])
        self.assertIn("5 open tasks in 1 subjects: 1 ready, 0 in progress, 1 blocked, 3 not started. 2 open proposed decisions.", page)

    def test_the_counts_say_which_branch_and_commit_they_are_from(self):
        sha = git(self.work, "rev-parse", "HEAD").strip()
        page = self.page(base="next", repo="o/r")
        self.assertIn(f"from `next` at [{sha[:10]}](https://github.com/o/r/commit/{sha})", page)
        self.assertIn("It counts on `next`, which holds all planning: sessions commit planning to it", page)
        self.assertIn(f"](https://github.com/o/r/blob/{sha}/planning/ALPHABETA.md)", page)

    def test_the_open_ci_failures_and_when_main_moved_are_shown(self):
        failures = ("# Open CI failures\n\n## Open failures\n\n| First seen | Job | Likely cause | Who fixes it | Fix |\n| --- | --- | --- | --- | --- |\n"
                    "| 2026-01-07, dev, run 5 | `shared / rest` | not known yet | unassigned | none yet |\n"
                    "| 2026-01-08, test, run 6 | `build / unit` | a test | `backup/ci-47` | 9e0b03ce2 (#720) |\n")
        write(self.work, "docs/ci-failures.md", failures)
        self.commit("Docs: two failures")
        sha = git(self.work, "rev-parse", "HEAD").strip()
        git(self.work, "push", "-q", "origin", "HEAD:refs/heads/main")
        git(self.work, "fetch", "-q", "origin")
        path = "repos/o/r/actions/workflows/promotion.yml/runs?branch=test&status=success&per_page=100&page=1"
        runs = {"workflow_runs": [{"id": 9, "head_branch": "test", "head_sha": sha, "updated_at": "2026-01-08T00:00:00Z"}]}
        asked = []
        page = self.page(repo="o/r", measures=False, get_api=lambda p: asked.append(p) or runs)
        self.assertEqual([path], asked)
        self.assertIn("5 open tasks in 1 subjects: 1 ready, 0 in progress, 1 blocked, 3 not started. 0 open proposed decisions. 2 open CI failures. "
                      "`main` has not moved for 1.5 days.", page)
        section = page.split("## CI of the integrated code", 1)[1].split("## Plans", 1)[0]
        self.assertIn(f"- 2 open CI failures in [`docs/ci-failures.md`](https://github.com/o/r/blob/{sha}/docs/ci-failures.md), 1 of them with a fix "
                      "merged and waiting for a green run. The oldest on `dev` was first seen on 2026-01-07 (2.5 days ago).", section)
        self.assertIn(f"- `main` last moved 2026-01-08 00:00 UTC, 1.5 days ago, to {sha[:10]} at the end of a green tier 5 run on `test`.", section)
        self.assertIn("While a failure on `dev` is more than a day old (a failed run of Pin updates excepted), or `main` has not moved", section)

    def test_without_the_list_or_main_the_page_says_what_it_could_not_count(self):
        page = self.page()
        self.assertIn("- `docs/ci-failures.md` is not in the checkout, so the open CI failures are not counted.", page)
        self.assertIn("- `origin/main` is not in the checkout, so when `main` last moved is not known.", page)

    def test_the_trend_has_a_point_per_day_from_the_first_commit_of_planning(self):
        day = datetime.datetime(2026, 1, 3, 10, 0, tzinfo=datetime.timezone.utc)
        git(self.work, "checkout", "-q", "--orphan", "history")
        git(self.work, "rm", "-q", "-r", "--cached", ".")
        for path in ("planning", "docs"):
            subprocess.run(["rm", "-rf", os.path.join(self.work, path)], check=True)
        write(self.work, "README.md", "before planning\n")
        dated_commit(self.work, "Before planning/ existed", day - datetime.timedelta(days=5))
        write(self.work, "planning/README.md", "# Planning\n\n| # | Subject | Goal | Status | Assigned |\n| --- | --- | --- | --- | --- |\n"
                                               "| 1 | [ALPHABETA](ALPHABETA.md) | g | queued | unassigned |\n")
        write(self.work, "planning/ALPHABETA.md", subject("ALPHABETA", [(1, "none"), (2, "none")]))
        dated_commit(self.work, "Planning: start", day)                                       # 01-03: the backlog starts at 2
        write(self.work, "planning/ALPHABETA.md", subject("ALPHABETA", [(1, "none"), (2, "none"), (3, "none"), (4, "none")]))
        dated_commit(self.work, "Planning: two more", day + datetime.timedelta(hours=3))       # 01-03: 2 opened
        dated_commit(self.work, "An unrelated change", day + datetime.timedelta(days=1))      # 01-04: nothing
        write(self.work, "planning/ALPHABETA.md", subject("ALPHABETA", [(2, "none"), (3, "none"), (4, "none"), (5, "none")]))
        dated_commit(self.work, "ALPHABETA-1: done; ALPHABETA-5 added", day + datetime.timedelta(days=3))  # 01-06: 1 opened, 1 closed
        write(self.work, "planning/ALPHABETA.md", subject("ALPHABETA", [(5, "none")]))
        dated_commit(self.work, "ALPHABETA-2, 3 and 4", day + datetime.timedelta(days=4))     # 01-07: 3 closed
        days = status_page.daily(status_page.tasks_at(self.work, status_page.planning_commits(self.work)), NOW.date())
        self.assertEqual([
            ("2026-01-03", 2, 0, 4), ("2026-01-04", 0, 0, 4), ("2026-01-05", 0, 0, 4), ("2026-01-06", 1, 1, 4),
            ("2026-01-07", 0, 3, 1), ("2026-01-08", 0, 0, 1), ("2026-01-09", 0, 0, 1)], [(d.isoformat(), o, c, b) for d, o, c, b in days])
        page = self.page()
        self.assertIn("From 2026-01-03, the first commit of `planning/`, to 2026-01-09", page)
        charts = re.findall(r"```mermaid\n(.*?)```", page.split("\n## Trend\n", 1)[1].split("\n## How the work goes\n", 1)[0], re.S)
        self.assertEqual(2, len(charts))
        for chart in charts:
            labels = re.search(r"x-axis \[(.*)\]", chart).group(1).split(", ")
            self.assertEqual(7, len(labels), chart)
            for values in re.findall(r"(?:bar|line) \[(.*)\]", chart):
                self.assertEqual(7, len(values.split(", ")), chart)
        self.assertIn('bar [2, 0, 0, 1, 0, 0, 0]', charts[0])
        self.assertIn('line [0, 0, 0, 1, 3, 0, 0]', charts[0])
        self.assertIn('line [4, 4, 4, 4, 1, 1, 1]', charts[1])

    def test_a_partial_clone_fetches_the_old_subject_files_in_one_request(self):
        git(self.remote, "config", "uploadpack.allowFilter", "true")
        git(self.remote, "config", "uploadpack.allowAnySHA1InWant", "true")
        partial = os.path.join(self.tmp.name, "partial")
        run_git(self.tmp.name, "clone", "-q", "--filter=blob:none", "--no-checkout", "file://" + self.remote, partial)
        commits = status_page.planning_commits(partial)
        self.assertEqual(2, len(commits))
        blobs = {blob for sha, _ in commits for _, blob in status_page.subject_blobs(partial, sha)}
        shas = [sha for sha, _ in commits]
        self.assertEqual(2, status_page.fetch_missing(partial, shas, blobs))
        self.assertEqual(0, status_page.fetch_missing(partial, shas, blobs))
        self.assertEqual([ids for _, ids in status_page.tasks_at(self.work, status_page.planning_commits(self.work))],
                         [ids for _, ids in status_page.tasks_at(partial, commits)])

    def test_the_retried_tests_come_from_the_promotion_reader_or_say_why_not(self):
        rows = [{"suite": "S", "test": "T.flaky", "runner": "xunit", "flaky": 2, "failed": 0, "where": {"Runner CI / linux"},
                 "last": "2026-01-08T00:00:00Z", "last_run": "https://x/run", "first_failure": "boom"}]
        page = self.page(repo="o/r", retried=True, fetch_retried=lambda: (rows, 3))
        self.assertIn("## Tests retried in the last 7 days\n\n1 test(s), from 3 retry report(s).", page)
        self.assertIn("| T.flaky | S | 2 | 0 | Runner CI / linux | [2026-01-08](https://x/run) | boom |", page)

        def broken():
            raise subprocess.CalledProcessError(1, ["gh", "api"])
        page = self.page(repo="o/r", retried=True, fetch_retried=broken)
        self.assertIn("The retry reports could not be read:", page)
        self.assertIn("no repository was given", self.page(retried=True))


class StatusPageOfThisRepository(unittest.TestCase):
    """The page of this checkout counts what the subject files at HEAD hold and what plan_status.py answers."""

    @classmethod
    def setUpClass(cls):
        cls.page = status_page.page(REPO, base="dev", now=datetime.datetime.now(datetime.timezone.utc), retried=False, measures=False)

    def test_each_subject_row_counts_the_rows_of_its_file(self):
        planning = os.path.join(REPO, "planning")
        files = check_plans.subject_files(planning)
        tasks = check_plans.task_dependencies(planning, files)
        rows = table(self.page, "## Subjects")
        for name in files:
            self.assertEqual(str(sum(1 for f, _ in tasks.values() if f == name)), rows[name[:-3]][1], name)
        self.assertEqual(f"**{len(tasks)}**", rows["Total"][1])

    def test_each_plan_row_counts_what_plan_status_answers(self):
        rows = table(self.page, "## Plans")
        for name, _, ids in status_page.plans_now(REPO):
            answer, _ = plan_status.statuses(REPO, [(i, "") for i in ids], base="dev")
            cells = [int(c) for c in rows[name]]
            got = dict(zip(("tasks",) + status_page.COLUMNS, cells))
            for status in ("merged", "blocked", "not started", "unknown"):
                self.assertEqual(sum(1 for r in answer if r[2] == status), got[status], (name, status))
            self.assertEqual(sum(1 for r in answer if r[2] == "in progress"), got["ready"] + got["in progress"], name)

    def test_the_trend_starts_at_the_first_commit_of_planning_and_ends_at_the_rows_of_head(self):
        out = subprocess.run(["git", "-C", REPO, "log", "--first-parent", "--reverse", "--format=%ct", "HEAD", "--", "planning/"],
                             capture_output=True, text=True, check=True, env=clean_env()).stdout.split()
        first = datetime.datetime.fromtimestamp(int(out[0]), datetime.timezone.utc).date()
        self.assertIn(f"From {first.isoformat()}, the first commit of `planning/`", self.page)
        if subprocess.run(["git", "-C", REPO, "status", "--porcelain", "--", "planning/"], capture_output=True, text=True, check=True,
                          env=clean_env()).stdout.strip():
            self.skipTest("planning/ has changes that are not committed, and the trend reads the commits")
        planning = os.path.join(REPO, "planning")
        total = len(check_plans.task_dependencies(planning, check_plans.subject_files(planning)))
        last = table(self.page, "| Day | Opened |")
        newest = next(iter(last.values()))
        self.assertEqual(str(total), newest[2])


def workflow_triggers(text):
    """{event: [the lines under it]} of a workflow's top-level `on:` block (standard library only, so read as text)."""
    events, current, inside = {}, None, False
    for line in text.splitlines():
        if re.match(r"^on:\s*$", line):
            inside = True
            continue
        if inside and re.match(r"^\S", line):
            break
        if not inside or not line.strip() or line.strip().startswith("#"):
            continue
        head = re.match(r"^  (\w[\w-]*):", line)
        if head:
            current = head.group(1)
            events[current] = []
        elif current:
            events[current].append(line.strip())
    return events


class StatusPageWorkflow(unittest.TestCase):
    """When the workflow Status page runs (docs/ci-lessons.md, "The status page")."""

    @classmethod
    def setUpClass(cls):
        cls.workflows = os.path.join(REPO, ".github", "workflows")
        with open(os.path.join(cls.workflows, "status.yml"), encoding="utf-8") as f:
            cls.text = f.read()
        cls.on = workflow_triggers(cls.text)

    def test_it_runs_on_a_push_to_dev_a_daily_schedule_and_by_hand(self):
        self.assertEqual({"push", "schedule", "workflow_dispatch"}, set(self.on))
        branches, _ = check_branches.trigger_branches(self.text, "push")
        self.assertEqual(["dev"], branches)

    def test_the_schedule_fires_once_a_day_outside_the_busy_hours_of_github(self):
        crons = [re.search(r"cron:\s*['\"]([^'\"]+)['\"]", line).group(1) for line in self.on["schedule"] if "cron:" in line]
        self.assertEqual(1, len(crons), crons)
        minute, hour, day, month, weekday = crons[0].split()
        self.assertTrue(minute.isdigit() and hour.isdigit(), f"{crons[0]} fires more than once a day")
        self.assertEqual(("*", "*", "*"), (day, month, weekday), crons[0])
        self.assertNotIn(int(minute), (0, 30), "a schedule on the hour or the half hour is the first GitHub delays")
        # 06:00 to 09:00 Pacific, in summer and in winter time.
        self.assertNotIn(int(hour), range(13, 18), f"{crons[0]} fires in the morning of the Pacific time zone")

    def test_runs_wait_for_each_other_and_none_is_cancelled(self):
        block = self.text.split("\nconcurrency:\n", 1)[1].split("\n\n", 1)[0]
        self.assertRegex(block, r"group:\s*status-page")
        self.assertRegex(block, r"cancel-in-progress:\s*false")

    def test_a_dispatch_runs_the_scripts_of_its_branch_and_commits_only_from_dev_or_main(self):
        self.assertIn("ref: ${{ github.event_name == 'workflow_dispatch' && github.sha || env.COUNT_ON }}", self.text)
        self.assertIn("python3 -I .status-scripts/scripts/status_page.py --root \"$GITHUB_WORKSPACE\"", self.text)
        commit = self.text.split("- name: Commit the page to the branch status", 1)[1].split("\n      - ", 1)[0]
        self.assertIn("if: github.ref == 'refs/heads/dev' || github.ref == 'refs/heads/main'", commit)

    def test_the_script_stops_with_its_own_error_well_before_the_jobs_limit(self):
        job = int(re.search(r"timeout-minutes:\s*(\d+)", self.text).group(1)) * 60
        limit = float(re.search(r"status_page\.py[^\n]*--time-limit (\d+)", self.text).group(1))
        self.assertLessEqual(limit, job - 120, "the script's limit leaves the checkout and the commit two minutes of the job's")


class TimeLimitOfARun(unittest.TestCase):
    """A run past --time-limit fails with the part it was in, not as a job cancelled at its limit (docs/ci-lessons.md, "The status page")."""

    def test_each_part_prints_its_time(self):
        log = io.StringIO()
        with status_page.Timer(log=log) as timer:
            with timer.phase("how the work goes"):
                with timer.phase("flaky tests from git"):
                    pass
        self.assertRegex(log.getvalue(), r"^status page: how the work goes > flaky tests from git: \d+\.\d s\nstatus page: how the work goes: ")

    def test_a_part_past_the_limit_stops_the_run_and_is_named(self):
        with self.assertRaises(status_page.TimeLimit) as caught:
            with status_page.Timer(0.2, log=io.StringIO()) as timer:
                with timer.phase("how the work goes"), timer.phase("GitHub API"):
                    subprocess.run([sys.executable, "-c", "import time; time.sleep(30)"], check=True)
        self.assertEqual("the status page ran past its limit of 0.2 s, in: how the work goes > GitHub API", str(caught.exception))

    def test_main_fails_with_the_error_and_writes_no_page(self):
        def slow(*args, **kwargs):
            with kwargs["phase"]("trend"):
                time.sleep(30)
        out, err = os.path.join(tempfile.mkdtemp(), "STATUS.md"), io.StringIO()
        original, status_page.page = status_page.page, slow
        try:
            with contextlib.redirect_stderr(err):
                self.assertEqual(1, status_page.main(["--time-limit", "0.2", "--out", out]))
        finally:
            status_page.page = original
        self.assertIn("::error::the status page ran past its limit of 0.2 s, in: trend.", err.getvalue())
        self.assertFalse(os.path.exists(out))


if __name__ == "__main__":
    unittest.main()
