import os
import shutil
import sys
import tempfile
import unittest

sys.path.insert(0, os.path.join(os.path.dirname(__file__), ".."))
import check_gvisor_cache as check  # noqa: E402

ROOT = os.path.abspath(os.path.join(os.path.dirname(__file__), "..", ".."))

CACHE_ACTION = """name: cache
runs:
  using: composite
  steps:
    - uses: actions/cache/restore@v4
      with:
        key: gvisor-${{ hashFiles('DbDataSandbox/src/DbDataSandbox/gvisor.pin') }}
    - run: bash DbDataSandbox/src/DbDataSandbox/install-gvisor.sh --archives "$RUNNER_TEMP/gvisor-archives"
    - uses: actions/cache/save@v4
    - run: echo "DBDATAKIT_GVISOR_RELEASE_BASE=file:///x" >> "$GITHUB_ENV"
"""


def workflow(steps, header=""):
    return f"name: t\n{header}on: push\njobs:\n  one:\n    runs-on: ubuntu-latest\n    steps:\n{steps}"


CHECKOUT = "      - uses: actions/checkout@v7\n"
CACHE = "      - uses: ./.github/actions/gvisor-cache\n"
INSTALL = "      - name: Install\n        run: sudo bash DbDataSandbox/src/DbDataSandbox/install-gvisor.sh\n"
PACKAGE = "      - name: Package\n        run: DbDataHost/scripts/package.sh 1.0.0 out\n"


class CheckGvisorCache(unittest.TestCase):
    def tree(self, files, action=CACHE_ACTION):
        root = tempfile.mkdtemp()
        self.addCleanup(shutil.rmtree, root, True)
        base = {".github/actions/gvisor-cache/action.yml": action} if action is not None else {}
        base.update(files)
        for relative, text in base.items():
            path = os.path.join(root, relative)
            os.makedirs(os.path.dirname(path), exist_ok=True)
            with open(path, "w", encoding="utf-8") as f:
                f.write(text)
        return root

    def problems(self, steps, header=""):
        return check.check(self.tree({".github/workflows/t.yml": workflow(steps, header)}))

    def test_a_job_with_the_cache_before_the_install_or_the_package_passes(self):
        self.assertEqual([], self.problems(CHECKOUT + CACHE + INSTALL))
        self.assertEqual([], self.problems(CHECKOUT + CACHE + PACKAGE))

    def test_an_install_or_a_package_without_the_cache_fails_naming_job_and_step(self):
        problems = self.problems(CHECKOUT + INSTALL)
        self.assertEqual(1, len(problems))
        self.assertIn("job one, step 2: it runs install-gvisor.sh", problems[0])
        self.assertIn("packages the host service", self.problems(CHECKOUT + PACKAGE)[0])
        self.assertEqual(1, len(self.problems(CHECKOUT + PACKAGE + CACHE)))

    def test_the_hosts_package_script_from_its_own_folder_needs_it_and_another_products_does_not(self):
        local = "      - name: Package\n        working-directory: DbDataHost\n        run: scripts/package.sh 1.0.0 out\n"
        self.assertEqual(1, len(self.problems(CHECKOUT + local)))
        other = "      - name: Package\n        working-directory: DbDataStore\n        run: scripts/package.sh win-x64 1.0.0 out\n"
        self.assertEqual([], self.problems(CHECKOUT + other))

    def test_setting_the_variable_by_hand_passes(self):
        step = "      - name: Install\n        env:\n          DBDATAKIT_GVISOR_RELEASE_BASE: file:///x\n        run: install-gvisor.sh\n"
        self.assertEqual([], self.problems(CHECKOUT + step))
        self.assertEqual([], self.problems(CHECKOUT + INSTALL, header="env:\n  DBDATAKIT_GVISOR_RELEASE_BASE: file:///x\n"))

    def test_an_action_without_the_pins_hash_or_a_missing_action_fails(self):
        action = CACHE_ACTION.replace("hashFiles('DbDataSandbox/src/DbDataSandbox/gvisor.pin')", "github.sha")
        problems = check.check(self.tree({}, action=action))
        self.assertEqual(1, len(problems))
        self.assertIn("hash of the pin", problems[0])
        self.assertEqual([".github/actions/gvisor-cache/action.yml: missing"], check.check(self.tree({}, action=None)))

    def test_the_repository_passes(self):
        self.assertEqual([], check.check(ROOT))


if __name__ == "__main__":
    unittest.main()
