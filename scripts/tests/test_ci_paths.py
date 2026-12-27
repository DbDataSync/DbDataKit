import os
import pathlib
import re
import subprocess
import sys
import unittest

sys.path.insert(0, os.path.join(os.path.dirname(__file__), ".."))
import affected  # noqa: E402
import ci_paths  # noqa: E402

REPO = os.path.abspath(os.path.join(os.path.dirname(__file__), "..", ".."))
WORKFLOWS = os.path.join(REPO, ".github", "workflows")

# Changes that start no product suite, and changes that must.
DOCS_ONLY = ["planning/ROLES.md", "planning/wip/X/X-1.md", ".claude/agents/reviewer.md", "docs/ci-lessons.md", "docs/formats.json",
             "docs/examples/excel-hello/taskpane.js", "CLAUDE.md", "Shared/src/DbDataKit.Store/README.md",
             "DbDataKit/docs/order.txt", "DbDataBuild/docs/research/function-matrix.csv", "DbDataSync/architecture/staging-value-types.md"]
# documentation a test reads or a project compiles in: its suite's unit tests run
DOCS_TESTED = {"DbDataBuild/DESIGN.md": "build", "DbDataSync/docs/install.md": "sync", "DbDataBuild/src/DbDataBuild.Cli/AgentKit/SKILL.md": "build"}
CODE = ["DbDataBuild/src/DbDataBuild.Cli/CliApp.cs", "Shared/web/shell/src/docs/DocsViewer.tsx", "Shared/src/DbDataKit.Store/Store.cs",
        "Directory.Packages.props", ".github/workflows/dbdatakit-ci.yml", "testenv/docker-compose.yml"]


_GIT_FILES = None


def git_files():
    global _GIT_FILES
    if _GIT_FILES is None:
        out = subprocess.run(["git", "ls-files"], cwd=REPO, check=True, capture_output=True, text=True).stdout
        _GIT_FILES = [line for line in out.splitlines() if line]
    return _GIT_FILES


def workflow(name):
    with open(os.path.join(WORKFLOWS, name), encoding="utf-8") as f:
        return f.read()


class GlobTests(unittest.TestCase):
    def test_patterns_match_as_github_does(self):
        self.assertTrue(ci_paths.matches(["**.md"], "CLAUDE.md"))
        self.assertTrue(ci_paths.matches(["**.md"], "a/b/c.md"))
        self.assertTrue(ci_paths.matches(["docs/**"], "docs/a/b.json"))
        self.assertFalse(ci_paths.matches(["docs/**"], "Shared/web/shell/src/docs/x.ts"))
        self.assertTrue(ci_paths.matches(["**/docs/**"], "Shared/web/shell/src/docs/x.ts"))
        self.assertTrue(ci_paths.matches(["**/*.cs"], "a.cs"))
        self.assertFalse(ci_paths.matches(["scripts/fetch-duckdb.*"], "scripts/x/fetch-duckdb.sh"))
        self.assertTrue(ci_paths.matches([".claude/**"], ".claude/agents/worker.md"))

    def test_paths_with_negations_take_the_last_match(self):
        paths = ["Shared/**", "!**.md"]
        self.assertFalse(ci_paths.would_run(paths=paths, changed=["Shared/README.md"]))
        self.assertTrue(ci_paths.would_run(paths=paths, changed=["Shared/README.md", "Shared/src/a.cs"]))
        self.assertFalse(ci_paths.would_run(paths=paths, changed=["planning/a.md"]))


class WorkflowFilterTests(unittest.TestCase):
    def test_no_suite_starts_on_a_push_or_a_pull_request_of_its_own(self):
        # the workflow Pull request runs for both and calls the suites scripts/affected.py chose (test_affected.py, test_promotion.py)
        for name in ci_paths.PRODUCT_WORKFLOWS + ["shared-ci.yml", "dist-ci.yml", "sandbox-wslc.yml", "repo-checks.yml", "planning-wip.yml"]:
            text = workflow(name)
            self.assertNotRegex(text, r"(?m)^  (push|pull_request):", name)

    def test_no_other_workflow_runs_on_every_push_and_pull_request_unfiltered_except_the_fast_ones(self):
        # A new CI workflow that triggers on dev without a path filter would run its suite for a planning commit: let the workflow Pull request
        # call it instead (or add it here, if it is fast).
        fast = {"backup-branch-cleanup.yml", "delete-merged-branch.yml",
                "pull-request.yml",   # starts on every pull request and push and chooses what to run with scripts/affected.py
                "status.yml"}         # the status page: Python with the standard library, under a minute, on every push to dev
        for name in sorted(os.listdir(WORKFLOWS)):
            if not name.endswith(".yml") or name in fast:
                continue
            text = workflow(name)
            for event in ("push", "pull_request"):
                if not re.search(rf"^  {event}:", text, re.M):
                    continue
                filtered = ci_paths.trigger_filter(text, event, "paths") or ci_paths.trigger_filter(text, event, "paths-ignore")
                self.assertTrue(filtered, f"{name} runs on every {event}: let the workflow Pull request call it (scripts/affected.py)")

    def test_docs_only_changes_select_no_product_suite(self):
        for f in DOCS_ONLY + ["scripts/kit_name_baseline.txt"]:
            suites = affected.affected(REPO, [f])["suites"]
            self.assertEqual({"repo"}, {name for name, s in suites.items() if s["run"]}, f)

    def test_a_document_that_is_tested_runs_unit_tests_and_no_engine(self):
        for f, suite in DOCS_TESTED.items():
            suites = affected.affected(REPO, [f])["suites"]
            self.assertTrue(suites[suite]["dotnet"], f)
            self.assertFalse(any(s[leg] for s in suites.values() for leg in ("own", "engines", "windows")), f)

    def test_code_changes_select_their_suites(self):
        for f in CODE:
            suites = affected.affected(REPO, [f, "planning/ROLES.md"])["suites"]
            self.assertTrue(any(s["run"] for name, s in suites.items() if name != "repo"), f)
        for scanned in ["Shared/src/DbDataKit.Store/Store.cs", "DbDataSync/src/DbDataSync.TaskRunner/Runner/SetPreflight.cs",
                        "DbDataBuild/src/DbDataBuild.Execution/MutationGate.cs", "DbDataGateway/src/DbDataGateway.Server/Data/GatewaySources.cs"]:
            self.assertTrue(affected.affected(REPO, [scanned])["suites"]["shared"]["run"], scanned)

    def test_every_file_of_the_checks_data_is_read_by_scripts_only(self):
        # A file in CHECK_DATA starts no product suite, so no build, product test or product workflow may read it. Its name may appear in scripts,
        # their tests, the workflows that are no product's, and the files no product suite starts for (planning, docs, Markdown).
        files = [f for f in git_files() if ci_paths.matches(ci_paths.CHECK_DATA, f)]
        self.assertIn("scripts/kit_name_baseline.txt", files)
        self.assertIn("scripts/branches-to-delete.txt", files)
        product = {f".github/workflows/{name}" for name in ci_paths.PRODUCT_WORKFLOWS} | {".github/workflows/_changes.yml"}
        stems = {os.path.splitext(os.path.basename(data))[0]: data for data in files}
        for path in git_files():
            if path in files or ci_paths.matches(ci_paths.PRODUCT_IGNORE, path):
                continue
            if (path.startswith("scripts/") and "/" not in path[len("scripts/"):] or path.startswith("scripts/tests/")
                    or path.startswith(".github/workflows/") and path not in product):
                continue
            try:
                with open(os.path.join(REPO, path), encoding="utf-8") as f:
                    text = f.read()
            except (UnicodeDecodeError, OSError):
                continue
            if path in product:
                text = text[text.find("\njobs:"):]     # the trigger names the files in its paths-ignore; a job must not
            for stem, data in stems.items():
                self.assertFalse(stem in text, f"{path} names {data}: a product reads it, so it cannot be in CHECK_DATA (scripts/ci_paths.py)")

    def test_repository_checks_skips_its_builds_for_exactly_what_the_products_ignore(self):
        m = re.search(r"^      ignore: '(.*)'$", workflow("repo-checks.yml"), re.M)
        self.assertIsNotNone(m)
        expression = re.compile(m.group(1))
        for f in DOCS_ONLY:
            self.assertTrue(expression.search(f), f)
        for f in CODE:
            self.assertFalse(expression.search(f), f)

    def test_the_release_guards_use_the_script(self):
        for name in ["dbdatagateway-release.yml", "dbdatarunner-release.yml", "dbdatastore-release.yml", "dbdatasync-release.yml", "dbdataworkspace-release.yml", "dbdataodbcproxy-release.yml", "suite-release.yml"]:
            text = workflow(name)
            self.assertNotIn("head_sha=$SHA&status=success", text, name)
            # a product's release names its CI to the shared guard, which runs the script
            targets = re.findall(r"require-green --workflow \.github/workflows/([\w.-]+)", text) + re.findall(r"^ +ci: \.github/workflows/([\w.-]+)$", text, re.M)
            self.assertTrue(targets, name)
            for target in targets:
                self.assertIn(target, ci_paths.PRODUCT_WORKFLOWS, name)
        guard = (pathlib.Path(REPO) / ".github" / "actions" / "release-guard" / "action.yml").read_text(encoding="utf-8")
        self.assertIn('scripts/ci_paths.py require-green --workflow "$CI"', guard)


class TriggerFilterTests(unittest.TestCase):
    TEXT = """name: X CI

on:
  # a comment
  pull_request:
    branches: [main]
    paths-ignore:
      - 'planning/**'
      - "**.md"
  push:
    branches: [main]
    paths:
      - 'src/**'
  workflow_dispatch:
    inputs:
      paths:
        description: not a filter

jobs:
  a:
    paths-ignore:
      - 'no'
"""

    def test_reads_the_list_of_one_trigger(self):
        self.assertEqual("X CI", ci_paths.workflow_name(self.TEXT))
        self.assertEqual(["planning/**", "**.md"], ci_paths.trigger_filter(self.TEXT, "pull_request", "paths-ignore"))
        self.assertIsNone(ci_paths.trigger_filter(self.TEXT, "push", "paths-ignore"))
        self.assertEqual(["src/**"], ci_paths.trigger_filter(self.TEXT, "push", "paths"))
        self.assertIsNone(ci_paths.trigger_filter(self.TEXT, "workflow_dispatch", "paths"))


class FindGreenTests(unittest.TestCase):
    """History c1 <- c2 <- c3 <- c4 (first parents); `changes` is what each commit changed."""

    def run_walk(self, green, changes, sha="c4"):
        order = ["c1", "c2", "c3", "c4"]

        def parent(c):
            i = order.index(c)
            return order[i - 1] if i else None

        def changed_between(a, b):
            files = []
            for c in order[order.index(a) + 1: order.index(b) + 1]:
                files += changes[c]
            return files

        return ci_paths.find_green(sha, ci_paths.PRODUCT_IGNORE, lambda c: c in green, changed_between, parent)

    def test_a_commit_with_its_own_green_run_passes(self):
        self.assertEqual(("c4", None), self.run_walk({"c4"}, {"c2": [], "c3": [], "c4": ["a.cs"]}))

    def test_docs_only_commits_after_a_green_one_are_covered_by_it(self):
        self.assertEqual(("c2", None), self.run_walk({"c2"}, {"c2": ["a.cs"], "c3": ["planning/A.md"], "c4": ["docs/x.md", "DbDataSync/docs/order.txt"]}))

    def test_an_untested_code_change_in_between_fails(self):
        found, reason = self.run_walk({"c1"}, {"c2": ["a.cs"], "c3": [], "c4": ["planning/A.md"]})
        self.assertIsNone(found)
        self.assertIn("a.cs", reason)

    def test_no_green_run_at_all_fails(self):
        found, reason = self.run_walk(set(), {"c2": [], "c3": [], "c4": ["planning/A.md"]})
        self.assertIsNone(found)
        self.assertIn("no commit before it", reason)


if __name__ == "__main__":
    unittest.main()
