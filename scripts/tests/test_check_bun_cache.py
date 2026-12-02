import os
import shutil
import subprocess
import sys
import tempfile
import unittest

sys.path.insert(0, os.path.join(os.path.dirname(__file__), ".."))
import check_bun_cache as check  # noqa: E402

ROOT = os.path.abspath(os.path.join(os.path.dirname(__file__), "..", ".."))

CACHE_ACTION = """name: cache
runs:
  using: composite
  steps:
    - uses: actions/cache/restore@v4
      with:
        key: bun-${{ hashFiles('bun.pin') }}
    - run: scripts/fetch-bun.sh --archives .bun-archives
    - uses: actions/cache/save@v4
    - run: echo "BUN_RELEASE_BASE=file:///x" >> "$GITHUB_ENV"
"""


def workflow(steps, header=""):
    return f"name: t\n{header}on: push\njobs:\n  one:\n    runs-on: ubuntu-latest\n    steps:\n{steps}"


CHECKOUT = "      - uses: actions/checkout@v7\n"
CACHE = "      - uses: ./.github/actions/bun-cache\n"
FETCH = "      - name: Fetch\n        run: scripts/fetch-bun.sh\n"


class CheckBunCache(unittest.TestCase):
    def tree(self, files):
        root = tempfile.mkdtemp()
        self.addCleanup(shutil.rmtree, root, True)
        base = {".github/actions/bun-cache/action.yml": CACHE_ACTION}
        base.update(files)
        for relative, text in base.items():
            path = os.path.join(root, relative)
            os.makedirs(os.path.dirname(path), exist_ok=True)
            with open(path, "w", encoding="utf-8") as f:
                f.write(text)
        return root

    def problems(self, steps, header="", **files):
        return check.check(self.tree({".github/workflows/t.yml": workflow(steps, header), **files}))

    def test_a_job_with_the_cache_before_the_fetch_passes(self):
        self.assertEqual([], self.problems(CHECKOUT + CACHE + FETCH))

    def test_a_fetch_without_the_cache_fails_and_names_job_and_step(self):
        problems = self.problems(CHECKOUT + FETCH)
        self.assertEqual(1, len(problems))
        self.assertIn("job one, step 2: it runs fetch-bun.sh", problems[0])

    def test_the_cache_after_the_fetch_is_too_late(self):
        self.assertEqual(1, len(self.problems(CHECKOUT + FETCH + CACHE)))

    def test_setting_the_variable_by_hand_passes(self):
        step = "      - name: Fetch\n        env:\n          BUN_RELEASE_BASE: file:///x\n        run: scripts/fetch-bun.sh\n"
        self.assertEqual([], self.problems(CHECKOUT + step))
        self.assertEqual([], self.problems(CHECKOUT + FETCH, header="env:\n  BUN_RELEASE_BASE: file:///x\n"))

    def test_a_comment_in_a_run_block_is_not_a_command(self):
        step = "      - name: Note\n        run: |\n          # scripts/fetch-bun.sh is not run here\n          echo hi\n"
        self.assertEqual([], self.problems(CHECKOUT + step))

    def test_packaging_the_workspace_needs_the_cache_from_any_folder(self):
        package = "      - name: Package\n        run: DbDataWorkspace/scripts/package.sh linux-x64 1.0.0 out\n"
        self.assertIn("packages the Workspace", self.problems(CHECKOUT + package)[0])
        self.assertEqual([], self.problems(CHECKOUT + CACHE + package))
        defaults = "defaults:\n  run:\n    working-directory: DbDataWorkspace\n"
        local = "      - name: Package\n        run: |\n          for rid in win-x64 linux-x64; do\n            scripts/package.sh \"$rid\" 1.0.0 out\n          done\n"
        self.assertEqual(1, len(self.problems(CHECKOUT + local, header=defaults)))
        self.assertEqual([], self.problems(CHECKOUT + CACHE + local, header=defaults))
        other = "      - name: Package\n        working-directory: DbDataStore\n        run: scripts/package.sh win-x64 1.0.0 out\n"
        self.assertEqual([], self.problems(CHECKOUT + other))

    def test_a_dockerfile_that_downloads_bun_itself_fails(self):
        problems = check.check(self.tree({"App/Dockerfile": "RUN scripts/fetch-bun.sh\n"}))
        self.assertEqual(1, len(problems))
        self.assertIn("App/Dockerfile", problems[0])
        good = "COPY bun.pin .bun-archive[s] /bun-archives/\nRUN BUN_RELEASE_BASE=file:///bun-archives scripts/fetch-bun.sh\n"
        self.assertEqual([], check.check(self.tree({"App/Dockerfile": good})))

    def test_a_dockerfile_that_builds_dotnet_from_the_sources_must_copy_bun_pin(self):
        build = "COPY Directory.Build.props Directory.Packages.props global.json ./\nCOPY Shared Shared\nRUN dotnet publish Gw/src/Gw.Server -o /app\n"
        problems = check.check(self.tree({"Gw/Dockerfile": build}))
        self.assertEqual(1, len(problems))
        self.assertIn("Gw/Dockerfile: builds .NET projects from the repository's sources without copying bun.pin", problems[0])
        fixed = build.replace("global.json ./", "global.json bun.pin ./")
        self.assertEqual([], check.check(self.tree({"Gw/Dockerfile": fixed})))
        published = "COPY --chown=1000:1000 publish/ /app/\n"   # a prebuilt program: nothing is compiled
        self.assertEqual([], check.check(self.tree({"Gw/Dockerfile": published})))

    def test_the_action_must_keep_the_pin_hash_in_the_key(self):
        problems = check.check(self.tree({".github/actions/bun-cache/action.yml": CACHE_ACTION.replace("hashFiles('bun.pin')", "'x'")}))
        self.assertEqual(1, len(problems))
        self.assertIn("hash of the pin", problems[0])

    def test_this_repository_passes(self):
        result = subprocess.run([sys.executable, "-I", os.path.join(ROOT, "scripts", "check_bun_cache.py"), ROOT], capture_output=True, text=True)
        self.assertEqual(0, result.returncode, result.stdout)


if __name__ == "__main__":
    unittest.main()
