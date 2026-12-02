import os
import sys
import unittest

sys.path.insert(0, os.path.join(os.path.dirname(__file__), ".."))
import test_retry_probe as probe  # noqa: E402

NAMES = {"once": "Retry.Fails_once", "twice": "Retry.Fails_twice", "passes": "Passes"}


def entry(test, result, attempts, message="the planted first failure"):
    return {"test": f"Planted.{test}", "result": result, "attempts": attempts, "first_failure": message}


class ProbeVerdicts(unittest.TestCase):
    """The probe's judgement of a planted run, which a run by hand relies on to fail when the retry does not work."""

    def test_the_versions_are_the_suites_own(self):
        versions = probe.package_versions()
        for name in ("xunit.v3", "Microsoft.Testing.Extensions.Retry", "xunit", "xunit.runner.visualstudio", "Microsoft.NET.Test.Sdk"):
            self.assertIn(name, versions)

    def test_once_passes_when_the_run_succeeds_and_the_report_lists_the_flaky_test(self):
        report = {"tests": [entry("Retry.Fails_once", "flaky", ["failed", "passed"])]}
        self.assertEqual(probe.expect(report, "r", False, 0, NAMES), [])

    def test_once_fails_when_the_run_failed_or_the_report_is_missing(self):
        report = {"tests": [entry("Retry.Fails_once", "flaky", ["failed", "passed"])]}
        self.assertEqual(len(probe.expect(report, "r", False, 1, NAMES)), 1)
        self.assertEqual(len(probe.expect(None, "r", False, 0, NAMES)), 1)

    def test_twice_needs_a_failed_run_and_the_failed_test_in_the_report(self):
        good = {"tests": [entry("Retry.Fails_once", "flaky", ["failed", "passed"]),
                          entry("Retry.Fails_twice", "failed", ["failed", "failed"], "every time")]}
        self.assertEqual(probe.expect(good, "r", True, 2, NAMES), [])
        self.assertEqual(len(probe.expect(good, "r", True, 0, NAMES)), 1)
        missing = {"tests": good["tests"][:1]}
        self.assertEqual(len(probe.expect(missing, "r", True, 2, NAMES)), 1)

    def test_mass_needs_a_failed_run_with_no_test_run_again_and_the_run_named_as_not_retried(self):
        good = {"tests": [], "not_retried": [{"suites": ["Planted.Tests"], "runner": "vstest", "failed": 22, "limit": 20}]}
        self.assertEqual(probe.judge(good, "r", "mass", 1, NAMES), [])
        self.assertEqual(len(probe.judge(good, "r", "mass", 0, NAMES)), 1)
        retried = dict(good, tests=[entry("Retry.Mass(n: 1)", "failed", ["failed", "failed"])])
        self.assertEqual(len(probe.judge(retried, "r", "mass", 1, NAMES)), 1)
        self.assertEqual(len(probe.judge({"tests": [], "not_retried": []}, "r", "mass", 1, NAMES)), 1)
        self.assertEqual(len(probe.judge(None, "r", "mass", 1, NAMES)), 1)

    def test_no_workflow_runs_the_probe(self):
        import check_test_retry
        self.assertEqual([p for p in check_test_retry.check_workflows(probe.ROOT) if "test_retry_probe" in p], [])

    def test_a_passing_test_in_the_report_is_a_problem(self):
        report = {"tests": [entry("Retry.Fails_once", "flaky", ["failed", "passed"]), entry("Retry.Passes", "flaky", ["failed", "passed"])]}
        self.assertEqual(len(probe.expect(report, "r", False, 0, NAMES)), 1)


if __name__ == "__main__":
    unittest.main()
