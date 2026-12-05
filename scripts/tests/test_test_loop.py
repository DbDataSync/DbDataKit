import os
import shutil
import subprocess
import sys
import tempfile
import unittest

sys.path.insert(0, os.path.join(os.path.dirname(__file__), ".."))
import test_loop  # noqa: E402

XUNIT_PASS = "\x1b[37m   Some.Tests  Total: 1, Errors: 0, Failed: 0, Skipped: 0, Not Run: 0, Time: 1.2s\x1b[0m\n"
XUNIT_NONE = "   Some.Tests  Total: 0, Errors: 0, Failed: 0, Skipped: 0, Not Run: 0, Time: 0.1s\n"
XUNIT_FAIL = ("    Some.Tests.T.A_test [FAIL]\n      Assert.Equal() Failure: Values differ\n      Expected: Tuple (null, 1)\n"
              "   Some.Tests  Total: 1, Errors: 0, Failed: 1, Skipped: 0, Not Run: 0, Time: 1.2s\n")
MTP_PASS = "Test run summary: Passed!\n  total: 1\n  failed: 0\n  succeeded: 1\n  skipped: 0\n  duration: 2s\n"
VSTEST_PASS = "Passed!  - Failed:     0, Passed:     1, Skipped:     0, Total:     1, Duration: 50 ms - Some.Tests.dll (net10.0)\n"
VSTEST_SKIPPED = "Passed!  - Failed:     0, Passed:     0, Skipped:     1, Total:     1, Duration: 5 ms - Some.Tests.dll (net10.0)\n"


class Outcome(unittest.TestCase):
    def test_a_run_passes_only_when_it_exits_0_and_ran_a_test(self):
        self.assertEqual(("passed", 1), test_loop.outcome(0, XUNIT_PASS))
        self.assertEqual(("passed", 1), test_loop.outcome(0, VSTEST_PASS))
        self.assertEqual(("passed", 1), test_loop.outcome(0, MTP_PASS))
        self.assertEqual(("failed", 1), test_loop.outcome(1, XUNIT_FAIL))

    def test_a_name_that_matches_no_test_or_only_a_skipped_one_is_not_a_pass(self):
        self.assertEqual(("no test ran", 0), test_loop.outcome(0, XUNIT_NONE))
        self.assertEqual(("no test ran", 0), test_loop.outcome(0, VSTEST_SKIPPED))
        self.assertEqual(("no test ran", 0), test_loop.outcome(0, "nothing printed"))

    def test_the_failure_lines_hold_the_test_and_the_assertion(self):
        lines = test_loop.failure_lines(XUNIT_FAIL)
        self.assertIn("    Some.Tests.T.A_test [FAIL]", lines)
        self.assertTrue(any("Assert.Equal() Failure" in l for l in lines))


class Command(unittest.TestCase):
    def setUp(self):
        self.root = tempfile.mkdtemp()
        self.addCleanup(shutil.rmtree, self.root, True)

    def project(self, reference):
        os.makedirs(os.path.join(self.root, "Some.Tests"), exist_ok=True)
        with open(os.path.join(self.root, "Some.Tests", "Some.Tests.csproj"), "w") as f:
            f.write(f'<Project><ItemGroup><PackageReference Include="{reference}" /></ItemGroup></Project>')
        return os.path.join(self.root, "Some.Tests")

    def test_an_xunit_v3_project_runs_its_built_executable_with_method(self):
        project = self.project("xunit.v3.mtp-v2")
        with self.assertRaises(ValueError) as unbuilt:
            test_loop.command(project, "Some.Tests.T.A_test", "Release")
        self.assertIn("no built executable under bin/Release", str(unbuilt.exception))
        exe = os.path.join(project, "bin", "Release", "net10.0", "Some.Tests")
        os.makedirs(os.path.dirname(exe))
        open(exe, "w").close()
        self.assertEqual([exe, "-method", "Some.Tests.T.A_test"], test_loop.command(project, "Some.Tests.T.A_test", "Release"))

    def test_a_microsoft_testing_platform_program_is_given_filter_method(self):
        project = self.project("Microsoft.Testing.Extensions.Retry")
        # the reference and the runner come from the Directory.Build.props above the project, as under Shared/tests
        with open(os.path.join(self.root, "Directory.Build.props"), "w") as f:
            f.write('<Project><PropertyGroup><UseMicrosoftTestingPlatformRunner>true</UseMicrosoftTestingPlatformRunner></PropertyGroup>'
                    '<ItemGroup><PackageReference Include="xunit.v3" /></ItemGroup></Project>')
        exe = os.path.join(project, "bin", "Release", "net10.0", "Some.Tests.exe")
        os.makedirs(os.path.dirname(exe))
        open(exe, "w").close()
        self.assertEqual("xunit3-mtp", test_loop.project_kind(project))
        self.assertEqual([exe, "--filter-method", "*A_test"], test_loop.command(project, "*A_test", "Release"))

    def test_a_vstest_project_runs_dotnet_test_with_a_filter(self):
        project = self.project("xunit")
        self.assertEqual(["dotnet", "test", project, "-c", "Release", "--no-build", "--filter", "FullyQualifiedName~A_test"],
                         test_loop.command(project, "A_test", "Release"))


class Loop(unittest.TestCase):
    def test_each_run_is_reported_and_the_output_of_a_failed_run_is_kept(self):
        out = tempfile.mkdtemp()
        self.addCleanup(shutil.rmtree, out, True)
        answers = iter([(0, XUNIT_PASS), (1, XUNIT_FAIL), (0, XUNIT_PASS)])
        ticks = iter(range(100))

        def runner(cmd, **_):
            code, text = next(answers)
            return subprocess.CompletedProcess(cmd, code, stdout=text)

        printed = []
        rows = test_loop.loop(["t"], 3, out, runner=runner, clock=lambda: next(ticks), echo=printed.append)
        self.assertEqual(["passed", "failed", "passed"], [r[1] for r in rows])
        self.assertIsNone(rows[0][4])
        with open(rows[1][4]) as f:
            self.assertEqual(XUNIT_FAIL, f.read())
        self.assertIn("run 2/3: failed (1 test(s), 1.0 s)", printed)
        self.assertIn("        Some.Tests.T.A_test [FAIL]", printed)
        text = test_loop.summary("Some.Tests.T.A_test", "Some.Tests", rows)
        self.assertIn("**2 of 3 runs passed**", text)
        self.assertIn("| 2 | failed | 1 | 1.0 | run-002.log |", text)


if __name__ == "__main__":
    unittest.main()
