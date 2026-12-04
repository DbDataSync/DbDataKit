import json
import os
import shutil
import sys
import tempfile
import unittest

sys.path.insert(0, os.path.join(os.path.dirname(__file__), ".."))
import solution_part  # noqa: E402

REPO = os.path.abspath(os.path.join(os.path.dirname(__file__), "..", ".."))
STATE = r"^DbDataKit\.(State|Scheduling|Runner)(\.|$)"

SLNX = """<Solution>
  <Folder Name="/src/">
    <Project Path="src/DbDataKit.State/DbDataKit.State.csproj" />
    <Project Path="src/DbDataKit.Config/DbDataKit.Config.csproj" />
  </Folder>
  <Folder Name="/tests/">
    <Project Path="tests/DbDataKit.State.Tests/DbDataKit.State.Tests.csproj" />
    <Project Path="tests/DbDataKit.Runner.TestPackage/DbDataKit.Runner.TestPackage.csproj" />
    <Project Path="tests/DbDataKit.Config.Tests/DbDataKit.Config.Tests.csproj" />
    <Project Path="tests/DbDataKit.StateMachine.Tests/DbDataKit.StateMachine.Tests.csproj" />
  </Folder>
</Solution>
"""


class PartTests(unittest.TestCase):
    def setUp(self):
        self.root = tempfile.mkdtemp()
        os.makedirs(os.path.join(self.root, "Shared"))
        with open(os.path.join(self.root, "Shared", "S.slnx"), "w", encoding="utf-8") as f:
            f.write(SLNX)

    def tearDown(self):
        shutil.rmtree(self.root)

    def read(self, rel):
        with open(os.path.join(self.root, rel), encoding="utf-8") as f:
            return json.load(f)["solution"]

    def test_the_matching_part_holds_only_the_test_projects_whose_names_match(self):
        solution_part.main(["--root", self.root, "Shared/S.slnx", "Shared/a.slnf", "--matching", STATE])
        part = self.read("Shared/a.slnf")
        self.assertEqual("S.slnx", part["path"])
        self.assertEqual(["tests/DbDataKit.State.Tests/DbDataKit.State.Tests.csproj",
                          "tests/DbDataKit.Runner.TestPackage/DbDataKit.Runner.TestPackage.csproj"], part["projects"])

    def test_the_rest_holds_every_other_project_so_the_two_parts_cover_the_solution(self):
        solution_part.main(["--root", self.root, "Shared/S.slnx", "Shared/a.slnf", "--matching", STATE])
        solution_part.main(["--root", self.root, "Shared/S.slnx", "Shared/b.slnf", "--rest", STATE])
        a, b = self.read("Shared/a.slnf")["projects"], self.read("Shared/b.slnf")["projects"]
        self.assertEqual([], [p for p in a if p in b])
        _, every = solution_part.read_projects(self.root, "Shared/S.slnx")
        self.assertEqual(sorted(every), sorted(a + b))
        self.assertIn("src/DbDataKit.State/DbDataKit.State.csproj", b)   # a library is never a test project, whatever its name
        self.assertIn("tests/DbDataKit.StateMachine.Tests/DbDataKit.StateMachine.Tests.csproj", b)

    def test_a_part_of_a_filter_names_the_filters_own_solution(self):
        with open(os.path.join(self.root, "Shared", "affected.slnf"), "w", encoding="utf-8") as f:
            json.dump({"solution": {"path": "S.slnx", "projects": ["tests\\DbDataKit.Config.Tests\\DbDataKit.Config.Tests.csproj",
                                                                   "tests/DbDataKit.State.Tests/DbDataKit.State.Tests.csproj"]}}, f)
        os.makedirs(os.path.join(self.root, "out"))
        solution_part.main(["--root", self.root, "Shared/affected.slnf", "out/b.slnf", "--rest", STATE])
        part = self.read("out/b.slnf")
        self.assertEqual("../Shared/S.slnx", part["path"])
        self.assertEqual(["tests/DbDataKit.Config.Tests/DbDataKit.Config.Tests.csproj"], part["projects"])


class TheSharedWorkflowTests(unittest.TestCase):
    """The Shared suite's jobs split its solution with the same expression, and every test project lands in exactly one of them."""

    def test_the_parts_of_the_shared_solution_cover_every_project_once(self):
        _, every = solution_part.read_projects(REPO, "Shared/DbDataKit.Shared.slnx")
        a = solution_part.part(every, STATE, rest=False)
        b = solution_part.part(every, STATE, rest=True)
        self.assertEqual(sorted(every), sorted(a + b))
        self.assertIn("tests/DbDataKit.State.Tests/DbDataKit.State.Tests.csproj", a)
        self.assertIn("tests/DbDataKit.Semantic.Tests/DbDataKit.Semantic.Tests.csproj", b)

    def test_the_workflow_uses_the_expression_these_tests_check(self):
        with open(os.path.join(REPO, ".github", "workflows", "_shared.yml"), encoding="utf-8") as f:
            text = f.read()
        self.assertIn(f"STATE_TESTS: '{STATE}'", text)


if __name__ == "__main__":
    unittest.main()
