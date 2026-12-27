import io
import os
import shutil
import sys
import tempfile
import unittest

sys.path.insert(0, os.path.join(os.path.dirname(__file__), ".."))
import checks  # noqa: E402

PASS = "print('fine')\n"
FAIL = "import sys\nprint('the rule is broken here')\nsys.exit(1)\n"


class ChecksTests(unittest.TestCase):
    def setUp(self):
        self.scripts = tempfile.mkdtemp(prefix="checks-")
        self.addCleanup(shutil.rmtree, self.scripts, ignore_errors=True)
        self.write("check_alpha.py", PASS)
        self.write("check_beta.py", PASS)
        self.write("premerge_gamma.py", PASS)
        self.write("helper.py", FAIL)
        self.write("tests/test_nothing.py", "import unittest\nclass T(unittest.TestCase):\n    def test_it(self):\n        pass\n")

    def write(self, name, text):
        path = os.path.join(self.scripts, name)
        os.makedirs(os.path.dirname(path), exist_ok=True)
        with open(path, "w", encoding="utf-8") as f:
            f.write(text)

    def main(self, *args):
        out = io.StringIO()
        code = checks.main(list(args), scripts=self.scripts, root=self.scripts, out=out)
        return code, out.getvalue()

    def test_it_discovers_every_check_in_the_folder_and_nothing_else(self):
        self.assertEqual(["check_alpha", "check_beta"], checks.discover(self.scripts))
        self.write("check_delta.py", PASS)
        code, out = self.main("--list")
        self.assertEqual(0, code)
        self.assertEqual(["check_alpha", "check_beta", "check_delta"], out.split())

    def test_premerge_adds_the_premerge_checks(self):
        self.assertEqual(["check_alpha", "check_beta", "premerge_gamma"], checks.discover(self.scripts, premerge=True))
        code, out = self.main("--premerge")
        self.assertEqual(0, code)
        self.assertIn("PASS  premerge_gamma", out)
        self.assertNotIn("premerge_gamma", self.main()[1])

    def test_a_failing_check_fails_the_run_and_shows_its_output(self):
        self.write("check_beta.py", FAIL)
        code, out = self.main()
        self.assertEqual(1, code)
        self.assertIn("PASS  check_alpha", out)
        self.assertIn("FAIL  check_beta", out)
        self.assertIn("      the rule is broken here", out)
        self.assertIn("1 passed, 1 failed", out)
        self.assertRegex(out, r"FAIL  check_beta\s+\d+\.\d\ds")

    def test_only_runs_one_check_by_any_spelling_of_its_name(self):
        self.write("check_beta.py", FAIL)
        for name in ("alpha", "check_alpha", "check_alpha.py"):
            code, out = self.main("--only", name)
            self.assertEqual(0, code, out)
            self.assertNotIn("check_beta", out)
        self.assertEqual(2, self.main("--only", "gamma")[0])
        self.assertEqual(0, self.main("--premerge", "--only", "gamma")[0])
        self.assertEqual(2, self.main("--only", "nothing")[0])

    def test_tests_adds_the_unittest_run(self):
        code, out = self.main("--tests")
        self.assertEqual(0, code, out)
        self.assertIn("PASS  tests", out)
        self.write("tests/test_broken.py", "import unittest\nclass T(unittest.TestCase):\n    def test_it(self):\n        self.fail('broken')\n")
        self.assertEqual(1, self.main("--tests")[0])

    def test_the_test_parts_run_every_test_once_and_a_failure_in_any_part_fails_the_run(self):
        self.write("tests/test_many.py", "import os, unittest\n"
                   "class T(unittest.TestCase):\n"
                   + "".join(f"    def test_{n}(self):\n        with open(os.environ['RAN'], 'a') as f:\n            f.write('{n}\\n')\n" for n in range(7)))
        ran = os.path.join(self.scripts, "ran.txt")
        os.environ["RAN"] = ran
        self.addCleanup(os.environ.pop, "RAN", None)
        sink = io.StringIO()
        for index in range(3):
            self.assertEqual(0, checks.run_test_part(os.path.join(self.scripts, "tests"), index, 3, stream=sink))
        with open(ran, encoding="utf-8") as f:
            self.assertEqual([str(n) for n in range(7)], sorted(f.read().split()), "each test runs in exactly one part")
        self.assertGreaterEqual(checks.test_parts(), 2)
        self.write("tests/test_broken.py", "import unittest\nclass T(unittest.TestCase):\n    def test_it(self):\n        self.fail('broken')\n")
        code, out = self.main("--tests")
        self.assertEqual(1, code)
        self.assertIn("FAIL  tests", out)
        self.assertIn("broken", out)

    def test_history_optional_reaches_only_the_checks_that_read_the_history(self):
        self.assertIn("--history-optional", checks.command(self.scripts, "check_plans", True))
        self.assertNotIn("--history-optional", checks.command(self.scripts, "check_alpha", True))
        with open(os.path.join(checks.SCRIPTS, "check_plans.py"), encoding="utf-8") as f:
            self.assertIn('"--history-optional"', f.read())

    def test_an_unknown_argument_is_refused(self):
        self.assertEqual(2, self.main("--everything")[0])

    def test_the_repository_holds_the_premerge_check_of_work_in_progress(self):
        self.assertIn("premerge_no_wip", checks.discover(premerge=True))
        self.assertNotIn("premerge_no_wip", checks.discover())


if __name__ == "__main__":
    unittest.main()
