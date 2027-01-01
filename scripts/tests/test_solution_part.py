import contextlib
import io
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
SYNC = r"^DbDataKit\.Sync\.(Engine|State|Verification|Drivers\.(MsSql|Postgres|MySql|Oracle|DuckDb|ArrowFlightSql|Jdbc))\.Tests$"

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

    def write_project(self, rel, text):
        path = os.path.join(self.root, "Shared", rel)
        os.makedirs(os.path.dirname(path), exist_ok=True)
        with open(path, "w", encoding="utf-8") as f:
            f.write(text)

    def test_a_program_under_tests_that_drops_the_test_framework_is_not_a_test_project(self):
        self.write_project("tests/DbDataKit.Sandbox.WslcProbe/DbDataKit.Sandbox.WslcProbe.csproj",
                           '<Project Sdk="Microsoft.NET.Sdk">\n  <ItemGroup>\n    <PackageReference Remove="xunit.v3" />\n'
                           '  </ItemGroup>\n</Project>\n')
        self.write_project("tests/DbDataKit.Config.Tests/DbDataKit.Config.Tests.csproj",
                           '<Project Sdk="Microsoft.NET.Sdk">\n  <PropertyGroup>\n    <IsTestProject>true</IsTestProject>\n'
                           '  </PropertyGroup>\n</Project>\n')
        folder = os.path.join(self.root, "Shared")
        self.assertFalse(solution_part.is_test("tests/DbDataKit.Sandbox.WslcProbe/DbDataKit.Sandbox.WslcProbe.csproj", folder))
        self.assertTrue(solution_part.is_test("tests/DbDataKit.Config.Tests/DbDataKit.Config.Tests.csproj", folder))
        self.assertFalse(solution_part.is_test("src/DbDataKit.Config/DbDataKit.Config.csproj", folder))

    def test_a_part_holding_only_a_program_under_tests_reports_no_test_project(self):
        # a pull request that changes only the probe: its affected filter holds that one project, and the rest part must not run `dotnet test`
        self.write_project("tests/DbDataKit.Sandbox.WslcProbe/DbDataKit.Sandbox.WslcProbe.csproj",
                           '<Project Sdk="Microsoft.NET.Sdk">\n  <ItemGroup>\n    <PackageReference Remove="xunit.v3" />\n'
                           '  </ItemGroup>\n</Project>\n')
        with open(os.path.join(self.root, "Shared", "affected.slnf"), "w", encoding="utf-8") as f:
            json.dump({"solution": {"path": "S.slnx", "projects": [
                "tests/DbDataKit.Sandbox.WslcProbe/DbDataKit.Sandbox.WslcProbe.csproj"]}}, f)
        out = io.StringIO()
        with contextlib.redirect_stdout(out):
            solution_part.main(["--root", self.root, "Shared/affected.slnf", "Shared/b.slnf", "--rest", STATE])
        self.assertEqual("Shared/b.slnf: 1 project(s), 0 test project(s)\n", out.getvalue())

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

    def test_the_sync_tests_run_in_syncs_workflow_and_in_no_part_of_the_shared_one(self):
        _, every = solution_part.read_projects(REPO, "Shared/DbDataKit.Shared.slnx")
        sync = solution_part.part(every, SYNC, rest=False)
        self.assertIn("tests/DbDataKit.Sync.Engine.Tests/DbDataKit.Sync.Engine.Tests.csproj", sync)
        self.assertIn("tests/DbDataKit.Sync.Drivers.Jdbc.Tests/DbDataKit.Sync.Drivers.Jdbc.Tests.csproj", sync)
        rest = solution_part.part(every, f"({STATE})|({SYNC})", rest=True)
        state = solution_part.part(every, STATE, rest=False)
        self.assertFalse(set(sync) & (set(rest) | set(state)))
        self.assertEqual(sorted(every), sorted(set(rest) | set(state) | set(sync)))
        for workflow in ("_shared.yml", "dbdatasync-ci.yml"):
            with open(os.path.join(REPO, ".github", "workflows", workflow), encoding="utf-8") as f:
                self.assertIn(f"SYNC_TESTS: '{SYNC}'", f.read(), workflow)

    def test_the_workflow_skips_the_test_step_of_a_part_with_no_test_project(self):
        with open(os.path.join(REPO, ".github", "workflows", "_shared.yml"), encoding="utf-8") as f:
            text = f.read()
        self.assertIn("      - name: Test\n        if: ${{ steps.pick.outputs.tests != '0' }}\n", text)

    def test_the_programs_under_the_shared_tests_folder_are_not_test_projects(self):
        folder = os.path.join(REPO, "Shared")
        self.assertFalse(solution_part.is_test("tests/DbDataKit.Sandbox.WslcProbe/DbDataKit.Sandbox.WslcProbe.csproj", folder))
        self.assertFalse(solution_part.is_test("tests/DbDataKit.Runner.TestPackage/DbDataKit.Runner.TestPackage.csproj", folder))
        self.assertTrue(solution_part.is_test("tests/DbDataKit.State.Tests/DbDataKit.State.Tests.csproj", folder))


if __name__ == "__main__":
    unittest.main()
