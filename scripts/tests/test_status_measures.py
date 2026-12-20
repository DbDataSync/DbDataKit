import datetime
import os
import re
import subprocess
import sys
import tempfile
import unittest

sys.path.insert(0, os.path.dirname(__file__))
sys.path.insert(0, os.path.join(os.path.dirname(__file__), ".."))
import status_measures  # noqa: E402
import status_page  # noqa: E402
from gitenv import clean_env, run_git  # noqa: E402

UTC = datetime.timezone.utc
NOW = datetime.datetime(2026, 1, 21, 12, 0, tzinfo=UTC)


def at(day, hour=9):
    return datetime.datetime(2026, 1, day, hour, 0, tzinfo=UTC)


def iso(when):
    return when.strftime("%Y-%m-%dT%H:%M:%SZ")


PROPOSALS = {
    "ALPHA-P1": "### ALPHA-P1: the first question (default, awaiting the owner)\n\n**Options.**\n\n1. As built (the default): one way.\n"
                "2. Another way.\n\n**Recommendation.** Option 2.\n\n",
    "ALPHA-P2": "### ALPHA-P2: the second question (default, awaiting the owner)\n\n**Options.**\n\n1. As built: one way.\n2. Another way.\n\n",
    "ALPHA-P3": "### ALPHA-P3: a design question (awaiting the owner)\n\n**Options.**\n\nA. One design.\nB. Another design.\n\n",
    "ALPHA-P4": "### ALPHA-P4: the fourth question (default, awaiting the owner)\n\n**Options.**\n\n1. As built: keep it.\n2. Change it.\n\n",
}


def subject(slug, rows, proposals=()):
    lines = "".join(f"| {slug}-{n} | {what} | none | S | a test |\n" for n, what in rows)
    return (f"# {slug}\n\n## Tasks\n\n| Task | What | Depends on | Size | Done when |\n| --- | --- | --- | --- | --- |\n{lines}\n"
            "## Proposed decisions\n\n" + "".join(PROPOSALS[p] for p in proposals))


class FixtureHistory(unittest.TestCase):
    """A history of two subjects, three review pull requests, two promotions and two changes of the working instructions, with every
    number of the measures worked out by hand below."""

    def setUp(self):
        self.tmp = tempfile.TemporaryDirectory()
        self.root = os.path.join(self.tmp.name, "repo")
        run_git(self.tmp.name, "init", "-q", "-b", "next", self.root)

    def tearDown(self):
        self.tmp.cleanup()

    def write(self, rel, text):
        path = os.path.join(self.root, rel)
        os.makedirs(os.path.dirname(path), exist_ok=True)
        with open(path, "w", encoding="utf-8") as f:
            f.write(text)

    def git(self, *args, when=None):
        env = clean_env({"GIT_AUTHOR_DATE": iso(when), "GIT_COMMITTER_DATE": iso(when)} if when else None)
        return subprocess.run(["git", "-C", self.root, "-c", "user.name=t", "-c", "user.email=t@t", "-c", "commit.gpgsign=false", *args],
                              capture_output=True, text=True, check=True, env=env).stdout

    def commit(self, message, when):
        self.git("add", "-A")
        self.git("commit", "-q", "--allow-empty", "-m", message, when=when)
        return self.git("rev-parse", "HEAD").strip()

    def merge(self, number, branch, when):
        self.git("checkout", "-q", "next")
        self.git("merge", "-q", "--no-ff", "-m", f"Merge pull request #{number} from o/{branch}", branch, when=when)
        return self.git("rev-parse", "HEAD").strip()

    def branch(self, name, commits):
        self.git("checkout", "-q", "-b", name)
        for message, when in commits:
            self.commit(message, when)
        self.git("checkout", "-q", "next")

    def flakes(self, *rows):
        self.write("docs/ci-flakes.md", "# Known flaky tests\n\n| Test | Signature of the failure | First seen | Fix |\n| --- | --- | --- | --- |\n"
                   + "".join(f"| `{test}` | it failed | {seen} | {fix} |\n" for test, seen, fix in rows))

    def build(self):
        alpha = [(1, "x"), (2, "x")]
        self.write("CLAUDE.md", "# Rules\n")
        self.write("planning/README.md", "# Planning\n")
        self.write("planning/ROLES.md", "# Roles\n")
        self.write("planning/CI.md", subject("CI", [(1, "x")]))
        self.write("planning/ALPHA.md", subject("ALPHA", alpha, PROPOSALS))
        self.commit("Planning: start", at(5))                                                     # backlog: ALPHA-1, ALPHA-2, CI-1
        alpha.append((3, "x"))
        self.write("planning/ALPHA.md", subject("ALPHA", alpha, PROPOSALS))
        self.flakes(("T1", "2026-01-04", "none yet"), ("T2", "2026-01-06", "fix task: none"))
        self.commit("CI: two flakes listed", at(6, 9))                                            # 2 flakes found
        self.commit("Planning: ALPHA-3, new work", at(6, 10))                                     # new work
        alpha.append((4, "x"))
        self.write("planning/ALPHA.md", subject("ALPHA", alpha, PROPOSALS))
        self.commit("ALPHA-2: done in part; the rest is ALPHA-4", at(6, 11))                      # follow-up; ALPHA-2 on main, lead 0
        self.branch("work/alpha", [("ALPHA-1: first part", at(6, 12)), ("ALPHA-1: second part", at(6, 14))])
        self.merge(10, "work/alpha", at(6, 18))                                                   # into main: 6 h; ALPHA-1 lead 0.25 d
        alpha.append((5, "x"))
        self.write("planning/ALPHA.md", subject("ALPHA", alpha, ["ALPHA-P3", "ALPHA-P4"]))
        self.commit('ALPHA-P1, ALPHA-P2: answered by the owner: P1 "Confirmed" (as built); P2 option 2', at(7))  # answer; confirmed, changed
        self.branch("work/batch-1", [("ALPHA-3: build it", at(8, 9)), ("ALPHA-5: build it", at(8, 10))])
        self.batch1 = self.merge(11, "work/batch-1", at(8, 12))                                   # into next: 3 h, 2 tasks
        self.write("planning/ROLES.md", "# Roles\n\nMore.\n")
        self.marked = self.commit("Planning: ROLES.md says more", at(12, 8))                      # the change of the instructions
        self.flakes(("T1", "2026-01-04", "fix merged (the wait)"), ("T2", "2026-01-06", "fix task: none"))
        self.write("src/wait.txt", "one\ntwo\nthree\n")
        self.commit("Fix the wait\n\nFlaky test: T1", at(13, 8))                                  # T1 fixed after 9.3 days; 5 lines
        self.write("planning/CI.md", subject("CI", [(1, "x"), (2, "x")]))
        self.commit("Planning: a new flake, its fix task CI-2", at(13, 9))                        # CI
        alpha += [(6, "x"), (7, "the flake of docs/ci-flakes.md")]
        self.write("planning/ALPHA.md", subject("ALPHA", alpha, ["ALPHA-P3", "ALPHA-P4"]))
        self.commit("An odd commit", at(13, 12))                                                  # unknown, CI
        self.git("checkout", "-q", "-b", "work/batch-2", self.batch1)
        self.commit("ALPHA-6: build it", at(13, 10))
        self.git("checkout", "-q", "next")
        self.flakes(("T1", "2026-01-04", "fix merged (the wait)"), ("T3", "2026-01-14", "none yet"))
        self.commit("CI: T2 left the list, T3 listed", at(14, 8))                                 # T2 closed, T3 found
        self.write("planning/ALPHA.md", subject("ALPHA", alpha))
        self.commit("ALPHA-P3 to ALPHA-P4: answered by the owner\n\n- ALPHA-P3: answered by the owner: \"B\".\n"
                    "- ALPHA-P4: answered by the owner: \"as built\".\n\nCo-Authored-By: t <t@t>", at(14, 9))  # unknown, confirmed
        self.batch2 = self.merge(12, "work/batch-2", at(14, 10))                                  # into next: 24 h, 1 task
        self.git("update-ref", "refs/remotes/origin/main", "HEAD")

    def api(self, broken=False):
        runs = {"work%2Falpha": [{"head_sha": "a1", "run_attempt": 1, "created_at": iso(at(6, 12))}],
                "work%2Fbatch-1": [{"head_sha": "b1", "run_attempt": 2, "created_at": iso(at(8, 9))},
                                   {"head_sha": "b1", "run_attempt": 1, "created_at": iso(at(8, 9))},
                                   {"head_sha": "b2", "run_attempt": 1, "created_at": iso(at(8, 10))},
                                   {"head_sha": "old", "run_attempt": 1, "created_at": iso(at(1))}],
                "work%2Fbatch-2": [{"head_sha": "c1", "run_attempt": 1, "created_at": iso(at(13, 10))}]}
        promotions = [
            {"head_branch": "next", "event": "workflow_dispatch", "status": "completed", "conclusion": "success", "head_sha": self.batch1,
             "created_at": iso(at(9, 0)), "updated_at": iso(at(9, 1))},
            {"head_branch": "next", "event": "workflow_dispatch", "status": "completed", "conclusion": "failure", "head_sha": self.batch1,
             "created_at": iso(at(14, 12)), "updated_at": iso(at(14, 13))},
            # tier 3 runs on test since dev and test replaced next; a run on dev only moves test and starts it, and does not count
            {"head_branch": "test", "event": "workflow_dispatch", "status": "completed", "conclusion": "success", "head_sha": self.batch2,
             "created_at": iso(at(15, 0)), "updated_at": iso(at(15, 2))},
            {"head_branch": "dev", "event": "workflow_dispatch", "status": "completed", "conclusion": "failure", "head_sha": self.batch2,
             "created_at": iso(at(14, 23)), "updated_at": iso(at(14, 23))},
            {"head_branch": "backup/x", "event": "push", "status": "completed", "conclusion": "failure", "head_sha": self.batch2,
             "created_at": iso(at(15, 3)), "updated_at": iso(at(15, 4))},
        ]
        self.calls = []

        def get(path):
            self.calls.append(path)
            if broken:
                raise subprocess.CalledProcessError(1, ["gh", "api", path])
            if "/actions/artifacts?" in path:
                return {"artifacts": [{"name": "retry-report-y-2", "created_at": iso(at(20))},
                                      {"name": "retry-report-x-1", "created_at": iso(at(13, 10))},
                                      {"name": "test-results", "created_at": iso(at(12, 1))}]}
            if "/pulls?" in path:
                return [{"number": 11, "merged_at": iso(at(8, 12)), "created_at": iso(at(8, 9))},
                        {"number": 12, "merged_at": iso(at(14, 10)), "created_at": iso(at(13, 10))},
                        {"number": 13, "merged_at": None, "created_at": iso(at(13, 11))}]
            if "/workflows/promotion.yml/runs" in path:
                branch = re.search(r"branch=([^&]+)", path).group(1)
                return {"workflow_runs": [r for r in promotions if r["head_branch"] == branch]}
            branch = re.search(r"branch=([^&]+)", path).group(1)
            return {"workflow_runs": runs.get(branch, [])}
        return get

    def section(self, broken=False, root=None):
        root = root or self.root
        blobs = status_page.Blobs(root)
        try:
            return "\n".join(status_measures.section(root, NOW, status_page.mermaid_xy, blobs.read, repo="o/r", get=self.api(broken),
                                                     fetch=lambda commits, wanted, path="planning":
                                                     status_page.fetch_missing(root, commits, wanted, path=path)))
        finally:
            blobs.close()

    def weekly(self, text, heading):
        part = text.split(heading, 1)[1].split("\n### ", 1)[0]
        return {cells[0]: cells[1:] for line in part.splitlines() if line.startswith("| 2026")
                for cells in [[c.strip() for c in line.strip().strip("|").split("|")]]}

    def test_the_weekly_numbers_of_each_measure(self):
        self.build()
        text = self.section()
        self.assertIn("The 3 rows of the first commit of `planning/` are the backlog", text)
        self.assertEqual({"2026-01-05": ["3", "1", "1", "1", "0"], "2026-01-12": ["3", "0", "0", "1", "2"],
                          "2026-01-19": ["0", "0", "0", "0", "0"]}, self.weekly(text, "### Where new task rows come from"))
        self.assertEqual({"2026-01-05": ["2", "1", "1", "0", "50%"], "2026-01-12": ["2", "1", "0", "1", "0%"],
                          "2026-01-19": ["0", "0", "0", "0", "–"]}, self.weekly(text, "### Answers that changed what was built"))
        self.assertEqual({"2026-01-05": ["2", "4.5", "2.0", "1.5"], "2026-01-12": ["1", "24.0", "1.0", "1.0"],
                          "2026-01-19": ["0", "–", "–", "–"]}, self.weekly(text, "### Review pull requests"))
        self.assertEqual({"2026-01-05": ["0", "–", "0"], "2026-01-12": ["1", "16.0", "1"], "2026-01-19": ["0", "–", "0"]},
                         self.weekly(text, "### From dev to main"))
        self.assertEqual({"2026-01-05": ["4", "0.4"], "2026-01-12": ["1", "1.7"], "2026-01-19": ["0", "–"]},
                         self.weekly(text, "### Lead time of a task"))
        # T1 and T2 listed in the first week; T1 fixed 9.3 days after its First seen date and T3 listed in the second, when T2 left the
        # list; the retry reports start in the second week (the oldest artifact the API holds); one rerun of work/batch-1 in the first
        self.assertEqual({"2026-01-05": ["2", "0", "–", "2", "0", "0", "–", "1"], "2026-01-12": ["1", "1", "9.3", "1", "1", "5", "1", "0"],
                          "2026-01-19": ["0", "0", "–", "1", "0", "0", "1", "0"]}, self.weekly(text, "### Flaky tests"))
        charts = re.findall(r"```mermaid\n(.*?)```", text, re.S)
        self.assertEqual(6, len(charts))
        self.assertIn('x-axis ["01-05", "01-12", "01-19"]', charts[0])
        self.assertIn("bar [3, 3, 0]", charts[0])
        self.assertIn("line [2, 0, 0]", charts[0])
        self.assertIn("GitHub API calls in this run: 8.", text)  # pulls and Promotion runs, each under both branch names, and the artifacts

    def test_the_change_of_the_instructions_has_the_14_days_before_and_after_it(self):
        self.build()
        text = self.section()
        part = text.split("### Changes of the working instructions", 1)[1]
        self.assertIn(f"The newest, [{self.marked[:9]}](https://github.com/o/r/commit/{self.marked}) on 2026-01-12 08:00 UTC: "
                      "Planning: ROLES.md says more", part)
        rows = {cells[0]: cells[1:] for line in part.split("<details>")[0].splitlines() if line.startswith("| ") and "---" not in line
                for cells in [[c.strip() for c in line.strip().strip("|").split("|")]]}
        self.assertEqual(["14 days before", "9 days after"], rows["Measure"])
        self.assertEqual({
            "New task rows": ["3", "3"], "Of them follow-ups (owner, task)": ["67%", "0%"], "Proposals answered": ["2", "2"],
            "Answered otherwise than built": ["50%", "0%"], "Review pull requests": ["2", "1"], "Hours from first push to merge (median)": ["4.5", "24.0"],
            "CI rounds per review (mean)": ["2.0", "1.0"], "Tasks per review (mean)": ["1.5", "1.0"],
            "Hours a merge into dev waits for main (median)": ["–", "16.0"], "Promotion runs that failed": ["0", "1"], "Tasks on main": ["4", "1"],
            "Lead time in days (median)": ["0.4", "1.7"], "Flaky tests found": ["2", "1"], "Flaky tests fixed": ["0", "1"],
            "Lines changed by Flaky test: commits": ["0", "5"], "CI jobs that retried a test": ["0", "2"]},
            {k: v for k, v in rows.items() if k != "Measure"})
        self.assertIn("All 2 changes, newest first", part)
        self.assertIn("| Planning: start | 14 | 0 → 6 |", part)

    def test_a_partial_clone_fetches_the_old_subject_files_and_counts_the_same(self):
        self.build()
        self.git("config", "uploadpack.allowFilter", "true")
        self.git("config", "uploadpack.allowAnySHA1InWant", "true")
        partial = os.path.join(self.tmp.name, "partial")
        run_git(self.tmp.name, "clone", "-q", "--filter=blob:none", "--no-checkout", "file://" + self.root, partial)
        run_git(partial, "update-ref", "refs/remotes/origin/main", "HEAD")
        run_git(partial, "config", "gc.auto", "0")
        packs = os.path.join(partial, ".git", "objects", "pack")

        def fetches():
            return len([name for name in os.listdir(packs) if name.endswith(".promisor")])

        before = fetches()
        self.assertEqual(self.section(), self.section(root=partial))
        # One request each for the old subject files, the old lists of flaky tests and the files of the "Flaky test:" commits; a file read
        # or a commit diffed alone would add a request of its own, which on the real history took longer than the job's limit.
        self.assertLessEqual(fetches() - before, 3)

    def test_without_the_api_the_git_measures_still_show(self):
        self.build()
        text = self.section(broken=True)
        self.assertIn("Not read in this run: the GitHub API could not be read:", text)
        self.assertEqual(["3", "1", "1", "1", "0"], self.weekly(text, "### Where new task rows come from")["2026-01-05"])
        self.assertEqual(["1", "1", "9.3", "1", "1", "5", "–", "–"], self.weekly(text, "### Flaky tests")["2026-01-12"])
        self.assertEqual(["2", "4.5", "–", "1.5"], self.weekly(text, "### Review pull requests")["2026-01-05"])
        self.assertEqual(["0", "–"], self.weekly(text, "### Lead time of a task")["2026-01-05"])

    def test_the_page_has_the_section_and_can_leave_it_out(self):
        self.build()
        page = status_page.page(self.root, base="next", now=NOW, retried=False, repo="o/r", get_api=self.api())
        self.assertIn("## How the work goes\n\nWeekly, from the week of 2026-01-05", page)
        totals = page.split("## Totals", 1)[1].split("## Plans", 1)[0]
        self.assertIn("New task rows, by where they come from: this week 0 (owner 0, follow-up 0, new work 0, unknown 0); last week 3 "
                      "(owner 0, follow-up 0, new work 1, unknown 2).", totals)
        self.assertIn("## How the work goes\n\nNot read in this run.", status_page.page(self.root, base="next", now=NOW, retried=False, measures=False))
        self.assertIn("no repository was given (`--repo`)", status_page.page(self.root, base="next", now=NOW, retried=False))


class RetryReports(unittest.TestCase):
    def test_the_artifacts_are_listed_back_to_the_given_time_only(self):
        listed = []

        def get(path):
            listed.append(path)
            page = int(re.search(r"[?&]page=(\d+)", path).group(1))
            # 100 artifacts a day, newest first, for 60 days
            return {"artifacts": [{"name": "retry-report-x-1" if i % 10 == 0 else "other", "created_at": iso(NOW - datetime.timedelta(minutes=7 + 14.4 * i))}
                                  for i in range((page - 1) * 100, page * 100) if i < 6000]}
        since = NOW - status_measures.RETRY_DAYS
        events, start = status_measures.retried_jobs(status_measures.GitHub("o/r", get), since)
        self.assertEqual(29, len(listed), "28 days of 100 artifacts a day, and the page that is older")
        self.assertEqual(since, start, "the weeks before the time listed back to show –")
        self.assertTrue(all(when >= since for when, _, _ in events))
        self.assertEqual(280, len(events))


class Answers(unittest.TestCase):
    def test_a_range_keeps_the_proposals_the_commit_removed(self):
        self.assertEqual(["CI-P4", "CI-P6", "CI-P7"], status_measures.proposal_ids("CI-P4 to P7: answered by the owner", {"CI-P6", "CI-P4"}))
        self.assertEqual(["SANDBOX-P27", "SANDBOX-P29", "RUNNER-P1"],
                         status_measures.proposal_ids("SANDBOX-P27, P29 and RUNNER-P1: answered by the owner: yes"))

    def test_a_verdict_compares_the_named_option_with_the_built_one(self):
        section = PROPOSALS["ALPHA-P1"]
        self.assertEqual(("1", "2"), status_measures.built_option(section))
        for text, expected in (('"Confirmed" (option 1, as built)', "confirmed"), ("option 2, with a note", "changed"), ("1, as built", "confirmed"),
                               ("as recommended", "changed"), ('"Leave it as it is"', "confirmed"), ("moved to docs/research", "changed"),
                               ("", "unknown")):
            self.assertEqual(expected, status_measures.verdict(text, section), text)
        self.assertEqual("unknown", status_measures.verdict("B, with a follow-up", PROPOSALS["ALPHA-P3"]))

    def test_an_answer_is_split_into_its_parts(self):
        self.assertEqual(['"1" (the MSI is left as it is; only the test)', "CI-P38 \"Option 1\""],
                         status_measures.segments('"1" (the MSI is left as it is; only the test); CI-P38 "Option 1"'))
        self.assertEqual(["intro", "CI-P5: as built.", "CI-P9: option 2"],
                         status_measures.segments("intro\n- CI-P5: as built. CI-P9: option 2\n\nCo-Authored-By: x"))


class Origins(unittest.TestCase):
    def test_each_kind_of_commit(self):
        cases = (("X-P1: answered by the owner: yes", "ALPHA", "ALPHA-9", "", "owner"),
                 ("Planning: ALPHA-9 written (approved by the owner)", "ALPHA", "ALPHA-9", "", "owner"),
                 ("Planning: ALPHA-9, not answered by the owner yet", "ALPHA", "ALPHA-9", "", "new work"),
                 ("Planning: two more CI flakes, fixed by CI-10", "CI", "CI-10", "", "new work"),
                 ("Planning: CI-43, the status page", "CI", "CI-43", "", "new work"),
                 ("Planning: a row", "ALPHA", "ALPHA-9", "| ALPHA-9 | docs/ci-flakes.md |", "new work"),
                 ("ALPHA-3: done; the rest is ALPHA-9", "ALPHA", "ALPHA-9", "", "follow-up"),
                 ("ALPHA-9: add the task row", "ALPHA", "ALPHA-9", "", "new work"),
                 ("APPHOSTING: the goal", "APPHOSTING", "APPHOSTING-2", "", "new work"),
                 ("Something else", "ALPHA", "ALPHA-9", "", "unknown"))
        for message, slug, ident, row, expected in cases:
            self.assertEqual(expected, status_measures.classify(message, slug, ident, row), message)


if __name__ == "__main__":
    unittest.main()
