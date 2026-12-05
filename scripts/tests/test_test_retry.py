import argparse
import json
import os
import shutil
import subprocess
import sys
import tempfile
import unittest
from xml.sax.saxutils import quoteattr, escape

sys.path.insert(0, os.path.join(os.path.dirname(__file__), ".."))
import test_retry  # noqa: E402

SCRIPT = os.path.abspath(os.path.join(os.path.dirname(__file__), "..", "test_retry.py"))
NS = "http://microsoft.com/schemas/VisualStudio/TeamTest/2010"


def trx(results, assembly="/w/bin/Release/net10.0/Suite.Tests.dll", adapter="executor://abc/xunit.v3/4.0.2", durations=None):
    """A TRX file like the ones xunit v3 and VSTest write: results are (test name, class, method, outcome, message); `durations`, when
    given, is each result's duration as TRX writes it (`hh:mm:ss.fffffff`)."""
    units, rows = [], []
    for i, (name, class_name, method, outcome, message) in enumerate(results):
        test_id = f"00000000-0000-0000-0000-{i:012d}"
        error = f"<Output><ErrorInfo><Message>{escape(message)}</Message></ErrorInfo></Output>" if message else ""
        duration = f" duration={quoteattr(durations[i])}" if durations else ""
        rows.append(f"<UnitTestResult testName={quoteattr(name)} outcome={quoteattr(outcome)} testId=\"{test_id}\"{duration}>{error}</UnitTestResult>")
        units.append(f"<UnitTest name={quoteattr(name)} id=\"{test_id}\" storage={quoteattr(assembly.lower())}>"
                     f"<TestMethod codeBase={quoteattr(assembly)} adapterTypeName={quoteattr(adapter)} className={quoteattr(class_name)} "
                     f"name={quoteattr(method)} /></UnitTest>")
    return (f"<TestRun xmlns=\"{NS}\"><Results>{''.join(rows)}</Results><TestDefinitions>{''.join(units)}</TestDefinitions></TestRun>")


def write(path, text):
    os.makedirs(os.path.dirname(path), exist_ok=True)
    with open(path, "w", encoding="utf-8") as f:
        f.write(text)


class Temp(unittest.TestCase):
    def setUp(self):
        self.dir = tempfile.mkdtemp()
        self.addCleanup(shutil.rmtree, self.dir, True)


class ReportFromTrx(Temp):
    def attempts(self, *attempts, run="abcde"):
        for number, results in enumerate(attempts, 1):
            write(os.path.join(self.dir, "Retries", run, str(number), "a.trx"), trx(results))

    def test_a_test_that_failed_then_passed_is_flaky_and_one_that_failed_twice_is_failed(self):
        self.attempts(
            [("N.C.Passes", "N.C", "Passes", "Passed", ""), ("N.C.Once", "N.C", "Once", "Failed", "first"),
             ("N.C.Twice", "N.C", "Twice", "Failed", "boom"), ("N.C.Case(n: 2)", "N.C", "Case", "Failed", "case")],
            [("N.C.Once", "N.C", "Once", "Passed", ""), ("N.C.Twice", "N.C", "Twice", "Failed", "boom again"),
             ("N.C.Case(n: 2)", "N.C", "Case", "Passed", "")])
        entries = {e["test"]: e for e in test_retry.trx_entries(self.dir)}
        self.assertEqual(set(entries), {"N.C.Once", "N.C.Twice", "N.C.Case(n: 2)"})
        self.assertEqual(entries["N.C.Once"]["result"], "flaky")
        self.assertEqual(entries["N.C.Once"]["attempts"], ["failed", "passed"])
        self.assertEqual(entries["N.C.Once"]["first_failure"], "first")
        self.assertEqual(entries["N.C.Twice"]["result"], "failed")
        self.assertEqual(entries["N.C.Twice"]["attempts"], ["failed", "failed"])
        self.assertEqual(entries["N.C.Twice"]["first_failure"], "boom")
        self.assertEqual(entries["N.C.Once"]["suite"], "Suite.Tests")
        self.assertEqual(entries["N.C.Once"]["runner"], "xunit-v3")

    def test_a_vstest_file_keeps_the_assemblys_own_case_and_names_its_runner(self):
        write(os.path.join(self.dir, "Retries", "r", "1", "a.trx"),
              trx([("N.C.T", "N.C", "T", "Failed", "x")], assembly="/w/bin/Release/net10.0/DbDataSync.Cli.Tests.dll",
                  adapter="executor://xunit/VsTestRunner3/netcore/"))
        [entry] = test_retry.trx_entries(self.dir)
        self.assertEqual(entry["suite"], "DbDataSync.Cli.Tests")
        self.assertEqual(entry["runner"], "vstest")
        self.assertEqual(entry["attempts"], ["failed"])
        self.assertEqual(entry["result"], "failed")

    def test_two_runs_in_one_folder_are_judged_apart(self):
        self.attempts([("N.C.T", "N.C", "T", "Failed", "x")], [("N.C.T", "N.C", "T", "Passed", "")], run="one")
        self.attempts([("N.C.U", "N.C", "U", "Passed", "")], run="two")
        [entry] = test_retry.trx_entries(self.dir)
        self.assertEqual((entry["test"], entry["result"]), ("N.C.T", "flaky"))

    def test_a_failure_message_is_cut_to_the_limit(self):
        self.attempts([("N.C.T", "N.C", "T", "Failed", "red " + "x" * 5000)])
        [entry] = test_retry.trx_entries(self.dir)
        self.assertTrue(entry["first_failure"].startswith("red x"))
        self.assertLessEqual(len(entry["first_failure"]), test_retry.MESSAGE_LIMIT + 3)

    def test_a_results_file_that_cannot_be_read_is_named_and_left_out(self):
        self.attempts([("N.C.T", "N.C", "T", "Failed", "x")])
        write(os.path.join(self.dir, "Retries", "abcde", "1", "broken.trx"), "<TestRun")
        [entry] = test_retry.trx_entries(self.dir)
        self.assertEqual(entry["test"], "N.C.T")

    def failing(self, count):
        return [(f"N.C.T{i:02d}", "N.C", f"T{i:02d}", "Failed", f"down {i}") for i in range(count)] + [("N.C.Ok", "N.C", "Ok", "Passed", "")]

    def test_a_run_that_stopped_after_more_than_the_limit_failed_is_named_and_its_tests_are_not_listed(self):
        self.attempts(self.failing(21), run="mass")
        self.attempts([("N.D.T", "N.D", "T", "Failed", "x")], [("N.D.T", "N.D", "T", "Passed", "")], run="other")
        entries, not_retried = test_retry.trx_runs(self.dir)
        self.assertEqual([(e["test"], e["result"]) for e in entries], [("N.D.T", "flaky")])
        self.assertEqual(not_retried, [{"suites": ["Suite.Tests"], "runner": "xunit-v3", "failed": 21, "limit": 20,
                                        "first_failure": "N.C.T00: down 0"}])

    def test_a_run_of_twenty_failures_lists_each_test(self):
        self.attempts(self.failing(20))
        entries, not_retried = test_retry.trx_runs(self.dir)
        self.assertEqual((len(entries), not_retried), (20, []))

    def test_the_report_and_summary_say_a_run_was_not_retried(self):
        self.attempts(self.failing(21))
        out = os.path.join(self.dir, "out", "retry-report.json")
        summary = os.path.join(self.dir, "summary.md")
        saved = dict(os.environ)
        os.environ["GITHUB_STEP_SUMMARY"] = summary
        try:
            test_retry.command_report(argparse.Namespace(results=self.dir, playwright=None, job="runner-linux", out=out))
        finally:
            os.environ.clear()
            os.environ.update(saved)
        with open(out, encoding="utf-8") as f:
            report = json.load(f)
        self.assertEqual(report["tests"], [])
        self.assertEqual([(r["suites"], r["failed"]) for r in report["not_retried"]], [(["Suite.Tests"], 21)])
        with open(summary, encoding="utf-8") as f:
            text = f.read()
        self.assertIn("### Tests not retried in runner-linux", text)
        self.assertIn("Suite.Tests: 21 tests failed in one run, more than 20, so none was run again", text)
        self.assertNotIn("### Tests retried", text)

    def test_nothing_failed_writes_no_report(self):
        self.attempts([("N.C.T", "N.C", "T", "Passed", "")])
        out = os.path.join(self.dir, "out", "retry-report.json")
        code = test_retry.command_report(argparse.Namespace(results=self.dir, playwright=None, job="j", out=out))
        self.assertEqual(code, 0)
        self.assertFalse(os.path.exists(out))

    def test_the_report_names_the_run_and_lists_the_tests(self):
        self.attempts([("N.C.T", "N.C", "T", "Failed", "x")], [("N.C.T", "N.C", "T", "Passed", "")])
        out = os.path.join(self.dir, "out", "retry-report.json")
        env = {"GITHUB_REPOSITORY": "o/r", "GITHUB_WORKFLOW": "Gateway CI", "RUNNER_OS": "Windows", "GITHUB_RUN_ID": "42",
               "GITHUB_RUN_ATTEMPT": "2", "GITHUB_SHA": "abc", "GITHUB_REF": "refs/heads/next", "GITHUB_SERVER_URL": "https://github.com"}
        saved = dict(os.environ)
        os.environ.update(env)
        os.environ.pop("GITHUB_STEP_SUMMARY", None)
        try:
            test_retry.command_report(argparse.Namespace(results=self.dir, playwright=None, job="gateway-windows", out=out))
        finally:
            os.environ.clear()
            os.environ.update(saved)
        with open(out, encoding="utf-8") as f:
            report = json.load(f)
        self.assertEqual(report["schema"], "retry-report/2")
        self.assertEqual(report["not_retried"], [])
        self.assertEqual((report["workflow"], report["job"], report["os"], report["run_id"], report["run_attempt"]),
                         ("Gateway CI", "gateway-windows", "Windows", 42, 2))
        self.assertEqual(report["run_url"], "https://github.com/o/r/actions/runs/42")
        self.assertRegex(report["date"], r"^\d{4}-\d\d-\d\dT\d\d:\d\d:\d\dZ$")
        self.assertEqual([(t["suite"], t["test"], t["result"]) for t in report["tests"]], [("Suite.Tests", "N.C.T", "flaky")])


class ReportFromPlaywright(Temp):
    def test_a_flaky_and_a_failed_story_are_listed_with_their_file_and_line(self):
        report = {
            "config": {"configFile": "/w/DbDataKit/tests/DbDataKit.Server.Web.Tests/playwright.config.ts"},
            "suites": [{"title": "runner.spec.ts", "file": "runner.spec.ts", "specs": [], "suites": [{
                "title": "the runner", "file": "runner.spec.ts", "suites": [], "specs": [
                    {"title": "pairs", "file": "runner.spec.ts", "line": 38, "tests": [{"projectName": "chromium", "results": [
                        {"status": "failed", "retry": 0, "error": {"message": "\x1b[31mError: database is locked\x1b[0m"}},
                        {"status": "passed", "retry": 1}]}]},
                    {"title": "pauses", "file": "runner.spec.ts", "line": 60, "tests": [{"results": [
                        {"status": "timedOut", "retry": 0, "errors": [{"message": "Timeout"}]},
                        {"status": "failed", "retry": 1, "error": {"message": "again"}}]}]},
                    {"title": "resumes", "file": "runner.spec.ts", "line": 80, "tests": [{"results": [{"status": "passed", "retry": 0}]}]},
                ]}]}],
        }
        path = os.path.join(self.dir, "playwright.json")
        write(path, json.dumps(report))
        entries = {e["test"]: e for e in test_retry.playwright_entries(path)}
        self.assertEqual(set(entries), {"runner.spec.ts:38 \u203a the runner \u203a pairs", "runner.spec.ts:60 \u203a the runner \u203a pauses"})
        pairs = entries["runner.spec.ts:38 \u203a the runner \u203a pairs"]
        self.assertEqual((pairs["suite"], pairs["runner"], pairs["result"], pairs["attempts"], pairs["first_failure"]),
                         ("DbDataKit.Server.Web.Tests", "playwright", "flaky", ["failed", "passed"], "Error: database is locked"))
        pauses = entries["runner.spec.ts:60 \u203a the runner \u203a pauses"]
        self.assertEqual((pauses["result"], pauses["attempts"], pauses["first_failure"]), ("failed", ["failed", "failed"], "Timeout"))


class FakeDotnet:
    """Stands in for `dotnet test`: reads --filter and --results-directory, and writes the TRX file VSTest would. `plan` maps a test's full name
    to its outcome on each run it is in; a test runs when the filter names it (FullyQualifiedName=) or there is no such filter."""

    def __init__(self, plan, exit_code_without_results=None):
        self.plan, self.calls, self.exit_code_without_results = plan, [], exit_code_without_results
        self.runs = {name: 0 for name in plan}

    def __call__(self, command):
        self.calls.append(command)
        if self.exit_code_without_results is not None:
            return self.exit_code_without_results
        test_filter = command[command.index("--filter") + 1] if "--filter" in command else ""
        named = {part.split("=", 1)[1].replace("\\", "") for part in test_filter.replace("(", " ").replace(")", " ").replace("&", " ").replace("|", " ").split()
                 if part.startswith("FullyQualifiedName=")}
        results = []
        for name, outcomes in self.plan.items():
            method_name = name.split("(")[0]
            if named and method_name not in named:
                continue
            outcome = outcomes[min(self.runs[name], len(outcomes) - 1)]
            self.runs[name] += 1
            class_name, method = method_name.rsplit(".", 1)
            results.append((name, class_name, method, outcome, f"{name} failed" if outcome == "Failed" else ""))
        folder = command[command.index("--results-directory") + 1]
        write(os.path.join(folder, "run.trx"), trx(results, adapter="executor://xunit/VsTestRunner3/netcore/"))
        return 1 if any(r[3] == "Failed" for r in results) else 0


class VsTestRetry(Temp):
    def vstest(self, fake, *command):
        args = argparse.Namespace(results=self.dir, command=["--", "dotnet", "test", "S.slnf", *command])
        return test_retry.command_vstest(args, run=fake)

    def test_a_test_that_fails_once_passes_the_run_and_only_the_failed_tests_run_again_within_the_commands_filter(self):
        fake = FakeDotnet({"N.C.Ok": ["Passed"], "N.C.Once": ["Failed", "Passed"], "N.C+Inner.Once": ["Failed", "Passed"]})
        self.assertEqual(self.vstest(fake, "--filter", "Category!=Integration"), 0)
        self.assertEqual(len(fake.calls), 2)
        second = fake.calls[1]
        self.assertEqual(second[second.index("--filter") + 1],
                         "(Category!=Integration)&(FullyQualifiedName=N.C+Inner.Once|FullyQualifiedName=N.C.Once)")
        self.assertEqual(fake.runs["N.C.Ok"], 1)
        self.assertIn("--logger", second)
        entries = {e["test"]: e["result"] for e in test_retry.trx_entries(self.dir)}
        self.assertEqual(entries, {"N.C.Once": "flaky", "N.C+Inner.Once": "flaky"})

    def test_a_test_that_fails_twice_fails_the_run(self):
        fake = FakeDotnet({"N.C.Ok": ["Passed"], "N.C.Twice": ["Failed", "Failed"], "N.C.Once": ["Failed", "Passed"]})
        self.assertNotEqual(self.vstest(fake), 0)
        self.assertEqual(len(fake.calls), 2)
        entries = {e["test"]: (e["result"], e["attempts"]) for e in test_retry.trx_entries(self.dir)}
        self.assertEqual(entries, {"N.C.Twice": ("failed", ["failed", "failed"]), "N.C.Once": ("flaky", ["failed", "passed"])})

    def test_a_theorys_cases_run_again_together_and_only_the_failed_case_is_judged(self):
        fake = FakeDotnet({"N.C.Case(n: 1)": ["Passed", "Failed"], "N.C.Case(n: 2)": ["Failed", "Passed"]})
        self.assertEqual(self.vstest(fake), 0)
        entries = {e["test"]: e["attempts"] for e in test_retry.trx_entries(self.dir)}
        self.assertEqual(entries, {"N.C.Case(n: 1)": ["passed", "failed"], "N.C.Case(n: 2)": ["failed", "passed"]})

    def test_more_than_the_limit_failed_runs_none_again(self):
        fake = FakeDotnet({f"N.C.T{i:02d}": ["Failed", "Passed"] for i in range(test_retry.RETRY_LIMIT + 1)})
        self.assertEqual(self.vstest(fake), 1)
        self.assertEqual(len(fake.calls), 1)
        entries, [not_retried] = test_retry.trx_runs(self.dir)
        self.assertEqual((entries, not_retried["failed"], not_retried["runner"]), ([], 21, "vstest"))

    def test_the_limit_of_failures_is_still_run_again(self):
        fake = FakeDotnet({f"N.C.T{i:02d}": ["Failed", "Passed"] for i in range(test_retry.RETRY_LIMIT)})
        self.assertEqual(self.vstest(fake), 0)
        self.assertEqual(len(fake.calls), 2)
        entries, not_retried = test_retry.trx_runs(self.dir)
        self.assertEqual((len(entries), not_retried), (20, []))

    def test_a_run_that_passes_runs_once(self):
        fake = FakeDotnet({"N.C.Ok": ["Passed"]})
        self.assertEqual(self.vstest(fake), 0)
        self.assertEqual(len(fake.calls), 1)

    def test_a_failure_with_no_failed_test_is_not_run_again(self):
        fake = FakeDotnet({}, exit_code_without_results=3)
        self.assertEqual(self.vstest(fake), 3)
        self.assertEqual(len(fake.calls), 1)

    def test_the_command_may_not_choose_the_results_folder_or_a_trx_logger(self):
        for options in (["--results-directory", "x"], ["--logger", "trx"], ["--logger=trx;LogFileName=a.trx"]):
            fake = FakeDotnet({"N.C.Ok": ["Passed"]})
            self.assertEqual(self.vstest(fake, *options), 2, options)
            self.assertEqual(fake.calls, [])

    def test_a_filter_too_long_for_a_command_line_runs_the_whole_command_again(self):
        plan = {f"N.C.Test{i:04d}_{'x' * 420}": ["Failed", "Passed"] for i in range(test_retry.RETRY_LIMIT)}
        fake = FakeDotnet(plan)
        self.assertEqual(self.vstest(fake, "--filter", "Category!=Integration"), 0)
        self.assertEqual(fake.calls[1][fake.calls[1].index("--filter") + 1], "Category!=Integration")

    def test_filter_values_escape_the_filter_language(self):
        self.assertEqual(test_retry.escape_filter_value("a(b)=c|d&e!f~g\\h"), "a\\(b\\)\\=c\\|d\\&e\\!f\\~g\\\\h")

    def test_the_command_line_runs_a_real_process(self):
        # the script end to end, with a Python stand-in for `dotnet test` that fails a test on its first run only
        fake = os.path.join(self.dir, "fake_dotnet.py")
        write(fake, "\n".join([
            "import os, sys",
            "args = sys.argv[1:]",
            "folder = args[args.index('--results-directory') + 1]",
            "os.makedirs(folder, exist_ok=True)",
            "marker = os.path.join(os.path.dirname(os.path.abspath(__file__)), 'ran')",
            "first = not os.path.exists(marker)",
            "open(marker, 'w').close()",
            "outcome = 'Failed' if first else 'Passed'",
            f"ns = {NS!r}",
            "open(os.path.join(folder, 'r.trx'), 'w').write(f'<TestRun xmlns=\"{ns}\"><Results><UnitTestResult testName=\"N.C.T\" outcome=\"{outcome}\" testId=\"1\" /></Results>'"
            " f'<TestDefinitions><UnitTest id=\"1\"><TestMethod codeBase=\"/x/S.Tests.dll\" className=\"N.C\" name=\"T\" /></UnitTest></TestDefinitions></TestRun>')",
            "sys.exit(1 if first else 0)",
        ]))
        results = os.path.join(self.dir, "results")
        done = subprocess.run([sys.executable, "-I", SCRIPT, "vstest", "--results", results, "--", sys.executable, "-I", fake, "test"],
                              capture_output=True, text=True)
        self.assertEqual(done.returncode, 0, done.stdout + done.stderr)
        out = os.path.join(self.dir, "report.json")
        done = subprocess.run([sys.executable, "-I", SCRIPT, "report", "--results", results, "--job", "j", "--out", out],
                              capture_output=True, text=True, env={k: v for k, v in os.environ.items() if k != "GITHUB_STEP_SUMMARY"})
        self.assertEqual(done.returncode, 0, done.stderr)
        self.assertIn("::warning title=Retried test (passed on the retry)::S.Tests: N.C.T", done.stdout)
        with open(out, encoding="utf-8") as f:
            self.assertEqual([(t["test"], t["result"]) for t in json.load(f)["tests"]], [("N.C.T", "flaky")])


class Durations(Temp):
    def test_the_slowest_classes_of_the_first_attempt_are_listed_with_each_assemblys_total(self):
        first = [("N.Slow.A", "N.Slow", "A", "Passed", ""), ("N.Slow.B", "N.Slow", "B", "Failed", "x"), ("N.Fast.C", "N.Fast", "C", "Passed", "")]
        write(os.path.join(self.dir, "Retries", "r1", "1", "a.trx"), trx(first, durations=["00:02:00.0000000", "00:01:00.5000000", "00:00:01.0000000"]))
        # the retry of the failed test is not counted again
        write(os.path.join(self.dir, "Retries", "r1", "2", "a.trx"), trx([first[1]], durations=["00:05:00.0000000"]))
        suites, classes, tests = test_retry.class_durations(self.dir)
        self.assertAlmostEqual(suites["Suite.Tests"], 181.5)
        self.assertEqual(classes[("Suite.Tests", "N.Slow")], (180.5, 2))
        lines = test_retry.duration_lines("job", suites, classes, 1, tests)
        self.assertIn("| Suite.Tests: `N.Slow` | 2 | 3.0 |", lines)
        self.assertIn("| Suite.Tests: `N.Slow.A` | 2.0 |", lines)
        self.assertNotIn("N.Fast", "\n".join(lines))

    def test_no_results_prints_a_line_and_succeeds(self):
        args = argparse.Namespace(results=self.dir, job="job", top=15)
        self.assertEqual(test_retry.command_durations(args), 0)

    def test_a_missing_or_odd_duration_counts_as_zero(self):
        self.assertEqual(test_retry.trx_seconds(None), 0.0)
        self.assertEqual(test_retry.trx_seconds("soon"), 0.0)
        self.assertEqual(test_retry.trx_seconds("01:00:01.5"), 3601.5)


if __name__ == "__main__":
    unittest.main()
