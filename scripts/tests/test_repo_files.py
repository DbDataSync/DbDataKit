import os
import shutil
import sys
import tempfile
import unittest
from pathlib import Path

sys.path.insert(0, os.path.join(os.path.dirname(__file__), ".."))
sys.path.insert(0, os.path.dirname(__file__))
import repo_files  # noqa: E402
from gitenv import run_git  # noqa: E402

import check_conflict_markers  # noqa: E402
import check_env_names  # noqa: E402
import check_package_versions  # noqa: E402
import check_secret_names  # noqa: E402
import check_solution  # noqa: E402

REPO = os.path.abspath(os.path.join(os.path.dirname(__file__), "..", ".."))
WORKTREE = ".claude/worktrees/agent-x/"
PROPS = '<Project><ItemGroup><PackageVersion Include="Npgsql" Version="10.0.3" /></ItemGroup></Project>'
SOLUTION = '<Solution>\n  <Project Path="A/A.csproj" />\n</Solution>\n'
CLEAN_PROJECT = '<Project><ItemGroup><PackageReference Include="Npgsql" /></ItemGroup></Project>'

# One file per check with a problem that check reports: (check, path, text). The old names are put together here so this file does not hold them.
VIOLATIONS = [
    (check_package_versions, "B/B.csproj", '<Project><ItemGroup><PackageReference Include="Npgsql" Version="9.0.3" /></ItemGroup></Project>'),
    (check_env_names, "notes.md", "DBGATEWAY" + "_PASSWORD\n"),
    (check_secret_names, "notes.md", "dbdata" + ":sync:connection:x\n"),
    (check_conflict_markers, "notes.md", "<" * 7 + " HEAD\n"),
    (check_solution, "B/B.csproj", CLEAN_PROJECT),
]


def tree(files):
    root = tempfile.mkdtemp()
    for rel, text in files.items():
        path = os.path.join(root, rel)
        os.makedirs(os.path.dirname(path), exist_ok=True)
        with open(path, "w", encoding="utf-8") as f:
            f.write(text)
    return root


def clean_repository(extra):
    """A repository with nothing for the checks above to report, plus the files in `extra`."""
    files = {"Directory.Packages.props": PROPS, "DbDataKit.slnx": SOLUTION, "A/A.csproj": CLEAN_PROJECT}
    files.update(extra)
    return tree(files)


class ListFiles(unittest.TestCase):
    def setUp(self):
        self.root = tree({
            "tracked.md": "a", "new.md": "b", "ignored.md": "c", "gone.md": "d",
            "A/bin/Debug/x.md": "e", WORKTREE + "x.md": "f", "web/node_modules/p/x.md": "g",
        })
        self.addCleanup(shutil.rmtree, self.root, True)

    def test_a_folder_that_is_not_a_repository_is_walked_without_the_skipped_folders(self):
        self.assertEqual(["gone.md", "ignored.md", "new.md", "tracked.md"], repo_files.list_files(self.root))

    def test_git_lists_tracked_and_new_files_but_not_ignored_or_deleted_ones(self):
        root = Path(self.root)
        (root / ".gitignore").write_text("ignored.md\n", encoding="utf-8")
        run_git(root, "init", "-q")
        run_git(root, "add", "-f", "tracked.md", "gone.md", ".gitignore", "A/bin/Debug/x.md")
        os.remove(root / "gone.md")
        # the worktree and the build output are left out even when no .gitignore names them, and when tracked
        self.assertEqual([".gitignore", "new.md", "tracked.md"], repo_files.list_files(self.root))

    def test_folder_names_given_are_left_out_too(self):
        self.assertEqual(["gone.md", "ignored.md", "new.md", "tracked.md"], repo_files.list_files(self.root, skip={"web"}))
        os.makedirs(os.path.join(self.root, "tests"))
        Path(self.root, "tests", "t.md").write_text("t", encoding="utf-8")
        self.assertNotIn("tests/t.md", repo_files.list_files(self.root, skip={"tests"}))

    def test_a_walk_that_starts_below_the_root_skips_the_worktrees_too(self):
        found = [os.path.relpath(os.path.join(folder, n), self.root).replace(os.sep, "/")
                 for folder, _dirs, names in repo_files.walk(os.path.join(self.root, ".claude")) for n in names]
        self.assertEqual([], found)

    def test_is_skipped(self):
        self.assertTrue(repo_files.is_skipped(".claude/worktrees"))
        self.assertTrue(repo_files.is_skipped(".claude/worktrees/agent-x/Shared"))
        self.assertTrue(repo_files.is_skipped("Shared/src/A/obj"))
        self.assertFalse(repo_files.is_skipped(".claude/agents"))
        self.assertFalse(repo_files.is_skipped("Shared/src/worktrees"))


class ChecksIgnoreTheWorktrees(unittest.TestCase):
    """A file with a problem inside an agent's worktree is another branch's file: no check that lists files through repo_files reports it."""

    def test_each_check_reports_the_problem_outside_a_worktree(self):
        for check, path, text in VIOLATIONS:
            with self.subTest(check=check.__name__):
                root = clean_repository({path: text})
                self.addCleanup(shutil.rmtree, root, True)
                self.assertNotEqual([], check.check(root))

    def test_each_check_passes_with_the_problem_inside_a_worktree(self):
        for check, path, text in VIOLATIONS:
            for repository in (False, True):
                with self.subTest(check=check.__name__, repository=repository):
                    root = clean_repository({WORKTREE + path: text})
                    self.addCleanup(shutil.rmtree, root, True)
                    if repository:
                        run_git(Path(root), "init", "-q")
                    self.assertEqual([], check.check(root))

    def test_the_repository_ignores_the_worktrees(self):
        with open(os.path.join(REPO, ".gitignore"), encoding="utf-8") as f:
            self.assertIn(repo_files.SKIP_PATHS[0] + "/", f.read().splitlines())


if __name__ == "__main__":
    unittest.main()
