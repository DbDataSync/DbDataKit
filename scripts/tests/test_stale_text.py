import io
import os
import sys
import tempfile
import unittest
from pathlib import Path
from unittest import mock

sys.path.insert(0, os.path.join(os.path.dirname(__file__), ".."))
import stale_text  # noqa: E402
from gitenv import clean_env, run_git  # noqa: E402


def write(root, path, text):
    target = Path(root, path)
    target.parent.mkdir(parents=True, exist_ok=True)
    target.write_text(text, encoding="utf-8")


def commit(root, message):
    run_git(root, "add", "-A")
    run_git(root, "-c", "user.name=t", "-c", "user.email=t@example.com", "commit", "-q", "-m", message)
    return run_git(root, "rev-parse", "HEAD").strip()


class StaleTextTests(unittest.TestCase):
    """A small repository where one commit renames a class, removes a setting and deletes a file; the text that names them is found."""

    def setUp(self):
        self.env = mock.patch.dict(os.environ, clean_env(), clear=True)
        self.env.start()
        self.addCleanup(self.env.stop)
        tmp = tempfile.TemporaryDirectory()
        self.addCleanup(tmp.cleanup)
        self.root = tmp.name
        run_git(self.root, "init", "-q", "-b", "dev")
        write(self.root, "src/Orders/OrderSyncRunner.cs",
              "// Runs the order sync.\npublic sealed class OrderSyncRunner\n{\n    public string StateEngine => _settings[\"state_engine\"];\n}\n")
        write(self.root, "src/Orders/Caller.cs",
              "public class Caller\n{\n    // hands the work to OrderSyncRunner once the batch is ready\n    public void Go() { }\n}\n")
        write(self.root, "src/Orders/SyncRunner.cs", "public static class SyncRunner { public static void Run() { } }\n")
        write(self.root, "scripts/old-sync.sh", "#!/bin/sh\necho old\n")
        write(self.root, "docs/orders.md",
              "# Orders\n\nThe `OrderSyncRunner` reads `state_engine` from the settings.\n"
              "Run `scripts/old-sync.sh` to sync by hand.\n"
              "Each order is synced once a day.\n"
              "`SyncRunner.Run` starts it.\n")
        write(self.root, "planning/ORDERS.md", "# ORDERS\n\n| ORDERS-1 | Rename OrderSyncRunner | none | S | it builds |\n")
        write(self.root, "docs/release-notes-pending.md", "- OrderSyncRunner was renamed.\n")
        self.base = commit(self.root, "the order sync")
        os.remove(os.path.join(self.root, "src/Orders/OrderSyncRunner.cs"))
        write(self.root, "src/Orders/OrderSyncWorker.cs",
              "// Runs the order sync.\npublic sealed class OrderSyncWorker\n{\n    public string StateEngine => \"sqlite\";\n}\n")
        os.remove(os.path.join(self.root, "scripts/old-sync.sh"))
        self.head = commit(self.root, "ORDERS-1: rename the runner, drop the state_engine setting")

    def mentions(self):
        return {(path, number): names for path, number, names, _line in stale_text.find(self.root, f"{self.base}..{self.head}")}

    def test_a_renamed_class_is_found_in_a_doc_a_comment_and_a_subject(self):
        found = self.mentions()
        for where in [("docs/orders.md", 3), ("src/Orders/Caller.cs", 3), ("planning/ORDERS.md", 3)]:
            self.assertIn("OrderSyncRunner", found.get(where, {}), where)
        self.assertTrue(found[("docs/orders.md", 3)]["OrderSyncRunner"].startswith(self.head[:7]))

    def test_a_removed_setting_is_found(self):
        self.assertIn("state_engine", self.mentions()[("docs/orders.md", 3)])

    def test_a_deleted_file_is_found_by_its_path(self):
        self.assertEqual(["scripts/old-sync.sh"], list(self.mentions()[("docs/orders.md", 4)]))

    def test_unrelated_lines_names_still_in_the_code_and_history_files_are_not_listed(self):
        found = self.mentions()
        self.assertNotIn(("docs/orders.md", 5), found)              # prose with no name
        self.assertNotIn(("docs/orders.md", 6), found)              # SyncRunner still exists
        self.assertFalse(any(path == "docs/release-notes-pending.md" for path, _ in found))
        self.assertFalse(any(path == "src/Orders/OrderSyncWorker.cs" for path, _ in found))
        self.assertEqual(4, len(found))

    def test_since_checked_reads_the_file_and_record_writes_the_head(self):
        write(self.root, stale_text.CHECKED, "# the newest commit checked\n" + self.base + "\n")
        out = io.StringIO()
        self.assertEqual(0, stale_text.main(["--since-checked", "--record"], root=self.root, out=out))
        self.assertIn("docs/orders.md:3: OrderSyncRunner", out.getvalue())
        self.assertIn("4 lines name something gone", out.getvalue())
        self.assertEqual("# the newest commit checked\n" + self.head + "\n", Path(self.root, stale_text.CHECKED).read_text(encoding="utf-8"))

    def test_bad_arguments_and_a_bad_range_exit_2(self):
        self.assertEqual(2, stale_text.main(["--record"], root=self.root, out=io.StringIO()))
        self.assertEqual(2, stale_text.main(["no-such..HEAD"], root=self.root, out=io.StringIO()))


class SplitterTests(unittest.TestCase):

    def test_comments_are_told_from_code(self):
        cs = stale_text.Splitter("a.cs")
        self.assertEqual(("", "/// docs"), cs.split("/// docs"))
        self.assertEqual(("x = 1;", " // why"), cs.split("x = 1; // why"))
        self.assertEqual(('var g = "db/*";', ""), cs.split('var g = "db/*";'))   # a glob in a string opens no block
        py = stale_text.Splitter("a.py")
        self.assertEqual("", py.split('"""A docstring')[0])
        self.assertEqual(("", "naming OldThing"), py.split("naming OldThing"))
        self.assertEqual(("", 'end"""'), py.split('end"""'))
        self.assertEqual(("x = 1", ""), py.split("x = 1"))

    def test_only_distinctive_tokens_are_names(self):
        self.assertEqual({"OrderSyncRunner", "state_engine", "--dry-run", "Orders.Sync", "/api/orders/{id}"},
                         {t for t in stale_text.tokens("OrderSyncRunner state_engine --dry-run Orders.Sync /api/orders/{id} the follow-up Task")
                          if stale_text.distinctive(t)})


if __name__ == "__main__":
    unittest.main()
