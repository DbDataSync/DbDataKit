import importlib.util
import json
import os
import tempfile
import unittest

ROOT = os.path.abspath(os.path.join(os.path.dirname(__file__), "..", ".."))
SCRIPT = os.path.join(ROOT, "DbDataHost", "tests", "host-files-listed.py")
CASES = os.path.join(ROOT, "Shared", "tests", "DbDataKit.Recovery.Tests", "matching-cases.json")
spec = importlib.util.spec_from_file_location("host_files_listed", SCRIPT)
tool = importlib.util.module_from_spec(spec)
spec.loader.exec_module(tool)
tool.DOC = os.path.join(ROOT, tool.DOC)


class TheHostFilesCheck(unittest.TestCase):
    """The host image's check's copy of RecoveryFiles.Matches, held to the cases RecoveryFilesTests also passes."""

    def test_a_pattern_names_the_paths_of_the_shared_cases(self):
        with open(CASES, encoding="utf-8") as f:
            cases = json.load(f)
        self.assertTrue(cases)
        for case in cases:
            with self.subTest(pattern=case["pattern"], path=case["path"]):
                self.assertEqual(case["matches"], tool.matches(case["pattern"], case["path"]))

    def test_a_host_folder_with_a_file_the_list_does_not_name_is_found(self):
        with tempfile.TemporaryDirectory() as folder:
            for path in ["host.yaml", "suite-root.sealed", "host-keys/suite/key.json", "runner.lock", "runner/server.yaml", "runner/unknown.yaml",
                         "signer/records/signer-records.json", "leftover.txt"]:
                full = os.path.join(folder, path)
                os.makedirs(os.path.dirname(full), exist_ok=True)
                with open(full, "w", encoding="utf-8") as f:
                    f.write("x")
            os.makedirs(os.path.join(folder, "stale.lock"))  # a folder that only a file pattern (`*.lock`) would name
            self.assertEqual(["leftover.txt", "runner/unknown.yaml", "stale.lock/"],
                             tool.unlisted(tool.entries(), "host", "host folder", folder))


if __name__ == "__main__":
    unittest.main()
