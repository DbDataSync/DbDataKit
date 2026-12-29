import json
import os
import sys
import tempfile
import unittest

sys.path.insert(0, os.path.join(os.path.dirname(os.path.abspath(__file__)), ".."))
import check_web_tests  # noqa: E402


class WebTestsAreRun(unittest.TestCase):
    def problems(self, scripts, workflow):
        with tempfile.TemporaryDirectory() as root:
            os.makedirs(os.path.join(root, "Shared/web/grid"))
            os.makedirs(os.path.join(root, ".github/workflows"))
            with open(os.path.join(root, "Shared/web/grid/package.json"), "w", encoding="utf-8") as f:
                json.dump({"name": "@x/grid", "scripts": scripts}, f)
            with open(os.path.join(root, ".github/workflows/ci.yml"), "w", encoding="utf-8") as f:
                f.write(workflow)
            return check_web_tests.check(root)

    def test_tests_and_type_check_no_workflow_runs_are_named(self):
        found = self.problems({"test": "vitest run", "typecheck": "tsc -p ."}, "# npm test -w @x/grid\nrun: npm test -w @x/grid-ui\n")
        self.assertEqual(2, len(found))
        self.assertIn("npm test -w @x/grid", found[0])
        self.assertIn("npm run typecheck -w @x/grid", found[1])

    def test_run_commands_count(self):
        self.assertEqual([], self.problems({"test": "vitest run", "typecheck": "tsc -p ."}, "npm run typecheck -w @x/grid\nnpm test -w @x/grid\n"))

    def test_a_build_that_type_checks_counts_for_the_type_check(self):
        scripts = {"typecheck": "tsc -p .", "build": "tsc -b && vite build"}
        self.assertEqual([], self.problems(scripts, "npm run build -w @x/grid\n"))
        self.assertEqual(1, len(self.problems(scripts, "npm run lint\n")))


if __name__ == "__main__":
    unittest.main()
