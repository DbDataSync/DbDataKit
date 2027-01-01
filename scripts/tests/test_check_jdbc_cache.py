import os
import subprocess
import sys
import tempfile
import unittest

sys.path.insert(0, os.path.join(os.path.dirname(__file__), ".."))
import check_jdbc_cache as check  # noqa: E402

ROOT = os.path.abspath(os.path.join(os.path.dirname(__file__), "..", ".."))

CACHE_ACTION = """name: cache
runs:
  using: composite
  steps:
    - uses: actions/cache/restore@v4
      with:
        key: jdbc-${{ hashFiles('Shared/tests/DbDataKit.Sync.Drivers.Jdbc.Tests/DbDataKit.Sync.Drivers.Jdbc.Tests.csproj') }}
    - run: dotnet msbuild x.csproj -t:DownloadJdbcJars -p:JdbcJarFolder=.jdbc-jars/
    - uses: actions/cache/save@v4
    - run: echo "DBDATAKIT_TEST_JDBC_JARS=/x" >> "$GITHUB_ENV"
"""


def tree(files):
    root = tempfile.mkdtemp()
    base = {".github/actions/jdbc-cache/action.yml": CACHE_ACTION}
    base.update(files)
    for rel, text in base.items():
        path = os.path.join(root, rel)
        os.makedirs(os.path.dirname(path), exist_ok=True)
        with open(path, "w", encoding="utf-8") as f:
            f.write(text)
    return root


def workflow(steps, header=""):
    return f"name: t\n{header}on: push\njobs:\n  one:\n    runs-on: ubuntu-latest\n    steps:\n{steps}"


CHECKOUT = "      - uses: actions/checkout@v7\n"
CACHE = "      - uses: ./.github/actions/jdbc-cache\n"
BUILD = "      - name: Build\n        run: dotnet build DbDataSync.slnf --configuration Release\n"
ON = "env:\n  DBDATAKIT_TEST_SKIP_JDBC: 'false'\n"


class CheckJdbcCache(unittest.TestCase):
    def problems(self, steps, header=ON, **files):
        return check.check(tree({".github/workflows/t.yml": workflow(steps, header), **files}))

    def test_a_job_with_the_cache_before_the_build_passes(self):
        self.assertEqual([], self.problems(CHECKOUT + CACHE + BUILD))

    def test_a_build_without_the_cache_fails_and_names_job_and_step(self):
        problems = self.problems(CHECKOUT + BUILD)
        self.assertEqual(1, len(problems))
        self.assertIn("job one, step 2", problems[0])

    def test_the_cache_after_the_build_is_too_late(self):
        self.assertEqual(1, len(self.problems(CHECKOUT + BUILD + CACHE)))

    def test_every_solution_that_holds_the_project_counts_and_others_do_not(self):
        for command in ("dotnet build DbDataKit.slnx -c Release", "dotnet test Shared/tests/DbDataKit.Sync.Drivers.Jdbc.Tests"):
            with self.subTest(command):
                self.assertEqual(1, len(self.problems(CHECKOUT + f"      - run: {command}\n")))
        self.assertEqual([], self.problems(CHECKOUT + "      - run: dotnet build DbDataKit.Shared.slnx -c Release\n"))
        self.assertEqual([], self.problems(CHECKOUT + "      - run: dotnet restore DbDataSync.slnf\n"))

    def test_a_build_with_jdbc_off_by_default_needs_no_cache(self):
        self.assertEqual([], self.problems(CHECKOUT + BUILD, header=""))
        self.assertEqual(1, len(self.problems(CHECKOUT + "      - run: dotnet build DbDataSync.slnf -p:SkipJdbc=false\n", header="")))

    def test_jdbc_left_out_passes(self):
        self.assertEqual([], self.problems(CHECKOUT + "      - run: dotnet build DbDataSync.slnf -p:SkipJdbc=true\n", header=""))
        self.assertEqual([], self.problems(CHECKOUT + BUILD, header="env:\n  DBDATAKIT_TEST_SKIP_JDBC: 'true'\n"))

    def test_setting_the_variable_by_hand_passes(self):
        step = "      - name: Build\n        env:\n          DBDATAKIT_TEST_JDBC_JARS: /jars\n        run: dotnet build DbDataSync.slnf\n"
        self.assertEqual([], self.problems(CHECKOUT + step))

    def test_a_comment_in_a_run_block_is_not_a_command(self):
        step = "      - name: Note\n        run: |\n          # dotnet build DbDataSync.slnf is not run here\n          echo hi\n"
        self.assertEqual([], self.problems(CHECKOUT + step))

    def test_the_action_must_keep_the_project_hash_in_the_key(self):
        problems = check.check(tree({".github/actions/jdbc-cache/action.yml": CACHE_ACTION.replace("hashFiles('Shared/tests/DbDataKit.Sync.Drivers.Jdbc.Tests/DbDataKit.Sync.Drivers.Jdbc.Tests.csproj')", "'x'")}))
        self.assertEqual(1, len(problems))
        self.assertIn("hash of the project file", problems[0])

    def test_this_repository_passes(self):
        result = subprocess.run([sys.executable, "-I", os.path.join(ROOT, "scripts", "check_jdbc_cache.py"), ROOT], capture_output=True, text=True)
        self.assertEqual(0, result.returncode, result.stdout)


if __name__ == "__main__":
    unittest.main()
