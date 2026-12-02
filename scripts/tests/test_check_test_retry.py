import os
import shutil
import sys
import tempfile
import unittest

sys.path.insert(0, os.path.join(os.path.dirname(__file__), ".."))
import check_test_retry as check  # noqa: E402

ROOT = os.path.abspath(os.path.join(os.path.dirname(__file__), "..", ".."))
RETRY = '--retry-failed-tests 1 --retry-failed-tests-max-tests 20 --report-xunit-trx --results-directory "${{ runner.temp }}/retry-results"'
REPORT = """      - name: Report the retried tests
        if: ${{ always() }}
        uses: ./.github/actions/retry-report
        with:
          name: NAME
"""
CONFIG = """export default defineConfig({
  retries: process.env.CI ? 1 : 0,
  reporter: process.env.CI ? [['list'], ['github'], ['json', { outputFile: 'results/playwright.json' }]] : [['list']],
})
"""


def workflow(*jobs):
    body = "".join(f"  {name}:\n    runs-on: ubuntu-latest\n    steps:\n      - uses: actions/checkout@v7\n{steps}" for name, steps in jobs)
    return f"name: t\non: push\njobs:\n{body}"


def report(name="one", extra=""):
    return REPORT.replace("NAME", name) + extra


class CheckTestRetry(unittest.TestCase):
    def tree(self, files):
        root = tempfile.mkdtemp()
        self.addCleanup(shutil.rmtree, root, True)
        for rel, text in files.items():
            path = os.path.join(root, rel)
            os.makedirs(os.path.dirname(path), exist_ok=True)
            with open(path, "w", encoding="utf-8") as f:
                f.write(text)
        return root

    def problems(self, text, name="ci.yml", extra=None):
        files = {f".github/workflows/{name}": text}
        files.update(extra or {})
        return check.check(self.tree(files))

    def test_the_repository_passes(self):
        self.assertEqual(check.check(ROOT), [])

    def test_an_xunit_v3_run_with_the_retry_and_a_report_passes(self):
        steps = f"      - run: dotnet test --project tests/A.Tests -c Release {RETRY}\n" + report()
        self.assertEqual(self.problems(workflow(("one", steps))), [])

    def test_an_xunit_v3_run_without_the_retry_is_refused(self):
        steps = "      - run: dotnet test --project tests/A.Tests -c Release\n" + report()
        [problem] = self.problems(workflow(("one", steps)))
        self.assertIn("--retry-failed-tests 1", problem)
        self.assertIn("job one, step 2", problem)

    def test_an_xunit_v3_run_without_the_limit_of_failures_is_refused(self):
        steps = f"      - run: dotnet test --project tests/A.Tests {RETRY.replace(' --retry-failed-tests-max-tests 20', '')}\n" + report()
        [problem] = self.problems(workflow(("one", steps)))
        self.assertIn("--retry-failed-tests-max-tests 20", problem)
        other = f"      - run: dotnet test --project tests/A.Tests {RETRY.replace('max-tests 20', 'max-tests 50')}\n" + report()
        self.assertEqual(len(self.problems(workflow(("one", other)))), 1)

    def test_no_workflow_runs_the_planted_tests_of_the_probe(self):
        steps = "      - run: python3 -I scripts/test_retry_probe.py --out \"$RUNNER_TEMP/retry-probe\"\n"
        for name in ("repo-checks.yml", "x-release.yml"):
            [problem] = self.problems(workflow(("probe", steps)), name=name)
            self.assertIn(f".github/workflows/{name} runs scripts/test_retry_probe.py", problem)
        commented = "      - run: echo hi  # scripts/test_retry_probe.py is run by hand\n"
        self.assertEqual(self.problems(workflow(("one", commented))), [])

    def test_a_built_test_executable_needs_the_retry_too(self):
        steps = "      - run: |\n          tests/A.Tests/bin/Release/net10.0/A.Tests --filter-class X\n" + report()
        [problem] = self.problems(workflow(("one", steps)))
        self.assertIn("A.Tests --filter-class X", problem)

    def test_a_vstest_run_must_go_through_the_wrapper(self):
        bare = "      - run: dotnet test DbDataSync.slnf --filter \"Category!=Integration\"\n" + report()
        [problem] = self.problems(workflow(("one", bare)))
        self.assertIn("VSTest", problem)
        wrapped = ('      - run: bash "$GITHUB_WORKSPACE/scripts/test_retry.sh" vstest --results "${{ runner.temp }}/retry-results" -- '
                   'dotnet test DbDataSync.slnf\n' + report())
        self.assertEqual(self.problems(workflow(("one", wrapped))), [])

    def test_a_job_that_runs_tests_needs_the_report_step_run_always(self):
        steps = f"      - run: dotnet test --project tests/A.Tests {RETRY}\n"
        [problem] = self.problems(workflow(("one", steps)))
        self.assertIn("no step that uses ./.github/actions/retry-report", problem)
        not_always = steps + report().replace("        if: ${{ always() }}\n", "")
        [problem] = self.problems(workflow(("one", not_always)))
        self.assertIn("always()", problem)

    def test_a_playwright_job_names_its_json_report(self):
        steps = "      - run: npx playwright test\n"
        [problem] = self.problems(workflow(("one", steps + report())))
        self.assertIn("playwright:", problem)
        named = steps + report(extra="          playwright: X.Web.Tests/results/playwright.json\n")
        self.assertEqual(self.problems(workflow(("one", named))), [])

    def test_two_reports_with_one_name_are_refused(self):
        steps = f"      - run: dotnet test --project tests/A.Tests {RETRY}\n" + report("same")
        [problem] = self.problems(workflow(("one", steps), ("two", steps)))
        self.assertIn("`same`", problem)

    def test_a_comment_is_not_a_command_and_a_release_workflow_is_left_out(self):
        commented = "      - run: echo hi # dotnet test --project tests/A.Tests\n"
        self.assertEqual(self.problems(workflow(("one", commented))), [])
        bare = "      - run: dotnet test tests/A.Tests -c Release\n"
        self.assertEqual(self.problems(workflow(("one", bare)), name="x-release.yml"), [])

    def test_a_playwright_configuration_retries_once_on_ci_and_writes_the_json_report(self):
        self.assertEqual(self.problems(workflow(), extra={"A/tests/W/playwright.config.ts": CONFIG}), [])
        problems = self.problems(workflow(), extra={"A/tests/W/playwright.config.ts": "export default defineConfig({ retries: 2 })\n"})
        self.assertEqual(len(problems), 2)
        self.assertTrue(all(p.startswith("A/tests/W/playwright.config.ts") for p in problems))
        ignored = {"A/tests/W/node_modules/x/playwright.config.ts": "{}", "A/tests/W/.retry-probe-1/playwright.config.ts": "{}"}
        self.assertEqual(self.problems(workflow(), extra=ignored), [])


if __name__ == "__main__":
    unittest.main()
