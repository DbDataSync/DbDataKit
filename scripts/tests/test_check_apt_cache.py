import os
import subprocess
import sys
import tempfile
import unittest

sys.path.insert(0, os.path.join(os.path.dirname(__file__), ".."))
import check_apt_cache as check  # noqa: E402

ROOT = os.path.abspath(os.path.join(os.path.dirname(__file__), "..", ".."))

CACHE_ACTION = """name: cache
runs:
  using: composite
  steps:
    - run: what="$(cat scripts/apt-install.sh)"
    - uses: actions/cache/restore@v4
      with:
        restore-keys: apt-
    - run: |
        docker build -f "$DOCKERFILE" --target apt-archives --output type=local,dest=x .
        sudo scripts/apt-install.sh --fill x $PACKAGES
    - uses: actions/cache/save@v4
"""
GOOD_DOCKERFILE = """FROM base AS apt-fill
RUN --mount=type=bind,source=scripts/apt-install.sh,target=/tmp/apt-install.sh bash /tmp/apt-install.sh --fill /out unixodbc
FROM scratch AS apt-archives
COPY --from=apt-fill /out /
FROM base
# apt-get install was here before
RUN --mount=type=bind,target=/ctx bash /ctx/scripts/apt-install.sh --archives /ctx/.apt-archives/app --clean unixodbc
"""


def tree(files):
    root = tempfile.mkdtemp()
    base = {
        ".github/actions/apt-cache/action.yml": CACHE_ACTION,
        "App/Dockerfile": GOOD_DOCKERFILE,
    }
    base.update(files)
    for rel, text in base.items():
        path = os.path.join(root, rel)
        os.makedirs(os.path.dirname(path), exist_ok=True)
        with open(path, "w", encoding="utf-8") as f:
            f.write(text)
    return root


def workflow(steps):
    return f"name: t\non: push\njobs:\n  one:\n    runs-on: ubuntu-latest\n    steps:\n{steps}"


CHECKOUT = "      - uses: actions/checkout@v7\n"
CACHE = "      - uses: ./.github/actions/apt-cache\n        with:\n          name: app\n          dockerfile: App/Dockerfile\n"
BUILD = "      - name: Image\n        run: docker build -f App/Dockerfile -t app .\n"


class CheckAptCache(unittest.TestCase):
    def problems(self, steps, **files):
        return check.check(tree({".github/workflows/t.yml": workflow(steps), **files}))

    def test_a_build_with_the_cache_before_it_passes(self):
        self.assertEqual([], self.problems(CHECKOUT + CACHE + BUILD))

    def test_a_build_without_the_cache_fails_and_names_job_and_step(self):
        problems = self.problems(CHECKOUT + BUILD)
        self.assertEqual(1, len(problems))
        self.assertIn("job one, step 2", problems[0])
        self.assertIn("App/Dockerfile", problems[0])

    def test_the_cache_after_the_build_or_for_another_dockerfile_is_not_enough(self):
        self.assertEqual(1, len(self.problems(CHECKOUT + BUILD + CACHE)))
        other = CACHE.replace("App/Dockerfile", "Other/Dockerfile")
        self.assertEqual(1, len(self.problems(CHECKOUT + other + BUILD)))

    def test_a_dockerfile_that_calls_apt_get_fails(self):
        problems = check.check(tree({"Other/Dockerfile": "FROM base\nRUN apt-get update \\\n    && apt-get install -y unixodbc\n"}))
        self.assertEqual(1, len(problems))
        self.assertIn("Other/Dockerfile: calls apt directly", problems[0])

    def test_a_dockerfile_without_the_stage_that_saves_its_packages_fails(self):
        text = "FROM base\nRUN --mount=type=bind,target=/ctx bash /ctx/scripts/apt-install.sh --archives /ctx/.apt-archives/app unixodbc\n"
        problems = check.check(tree({"App/Dockerfile": text}))
        self.assertEqual(1, len(problems))
        self.assertIn("no stage apt-archives", problems[0])

    def test_a_run_step_that_calls_apt_get_fails_and_a_comment_does_not(self):
        step = "      - run: sudo apt-get update && sudo apt-get install -y wixl\n"
        problems = self.problems(CHECKOUT + step)
        self.assertEqual(1, len(problems))
        self.assertIn("a run step calls apt directly", problems[0])
        comment = "      - name: Note\n        run: |\n          # apt-get install wixl is not run here\n          echo hi\n"
        self.assertEqual([], self.problems(CHECKOUT + comment))

    def test_a_composite_action_that_calls_apt_get_fails(self):
        action = "runs:\n  using: composite\n  steps:\n    - shell: bash\n      run: |\n        sudo apt-get install -y -q wixl\n"
        problems = check.check(tree({".github/actions/msi/action.yml": action}))
        self.assertEqual(1, len(problems))
        self.assertIn(".github/actions/msi/action.yml", problems[0])

    def test_a_run_step_that_lets_playwright_install_packages_fails(self):
        for command in ("npx playwright install --with-deps chromium", "npx playwright install chromium --with-deps",
                        "sudo npx playwright install-deps chromium"):
            step = f"      - name: Browser\n        run: |\n          npm ci\n          {command}\n"
            problems = self.problems(CHECKOUT + step)
            self.assertEqual(1, len(problems), command)
            self.assertIn("lets Playwright install packages", problems[0])
            self.assertIn("./.github/actions/playwright-chromium", problems[0])

    def test_a_dry_run_of_install_deps_and_an_install_without_deps_pass(self):
        step = ("      - run: |\n          npx playwright install-deps --dry-run chromium\n          npx playwright install chromium\n"
                "          # npx playwright install --with-deps chromium was here before\n")
        self.assertEqual([], self.problems(CHECKOUT + step))

    def test_a_composite_action_that_lets_playwright_install_packages_fails(self):
        action = "runs:\n  using: composite\n  steps:\n    - shell: bash\n      run: npx playwright install --with-deps chromium\n"
        problems = check.check(tree({".github/actions/browser/action.yml": action}))
        self.assertEqual(1, len(problems))
        self.assertIn(".github/actions/browser/action.yml", problems[0])

    def test_a_compose_file_that_builds_such_a_dockerfile_needs_the_cache(self):
        compose = "services:\n  app:\n    build:\n      context: .\n      dockerfile: App/Dockerfile\n"
        step = "      - name: Up\n        run: dist/compose/check.sh dist/compose/app.yml app\n"
        files = {"dist/compose/app.yml": compose}
        self.assertEqual(1, len(self.problems(CHECKOUT + step, **files)))
        self.assertEqual([], self.problems(CHECKOUT + CACHE + step, **files))

    def test_a_testenv_engine_built_from_such_a_dockerfile_needs_the_cache(self):
        compose = ("services:\n  plain:\n    profiles: [plain]\n    image: x\n  logical:\n    profiles: [logical]\n    build:\n      context: ..\n"
                   "      dockerfile: App/Dockerfile\n")
        files = {"testenv/docker-compose.yml": compose}
        plain = "      - run: testenv/testenv.sh up plain\n"
        logical = "      - run: testenv/testenv.sh up plain logical\n"
        self.assertEqual([], self.problems(CHECKOUT + plain, **files))
        problems = self.problems(CHECKOUT + logical, **files)
        self.assertEqual(1, len(problems))
        self.assertIn("testenv engine logical", problems[0])
        self.assertEqual([], self.problems(CHECKOUT + CACHE + logical, **files))
        self.assertEqual(1, len(self.problems(CHECKOUT + "      - run: testenv/testenv.sh up\n", **files)))

    def test_a_matrix_build_needs_the_cache_for_the_matrix_dockerfile(self):
        build = '      - run: docker build -f "${{ matrix.dockerfile }}" .\n'
        self.assertEqual(1, len(self.problems(CHECKOUT + build)))
        cache = "      - uses: ./.github/actions/apt-cache\n        with:\n          name: x\n          dockerfile: ${{ matrix.dockerfile }}\n"
        self.assertEqual([], self.problems(CHECKOUT + cache + build))

    def test_the_action_must_keep_the_script_in_its_key_and_an_older_week(self):
        action = CACHE_ACTION.replace('what="$(cat scripts/apt-install.sh)"', "what=x").replace("restore-keys: apt-", "")
        problems = check.check(tree({".github/actions/apt-cache/action.yml": action}))
        self.assertEqual(2, len(problems))
        self.assertIn("install script", problems[0])
        self.assertIn("older week", problems[1])

    def test_this_repository_passes(self):
        result = subprocess.run([sys.executable, "-I", os.path.join(ROOT, "scripts", "check_apt_cache.py"), ROOT], capture_output=True, text=True)
        self.assertEqual(0, result.returncode, result.stdout)


if __name__ == "__main__":
    unittest.main()
