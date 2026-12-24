import json
import os
import sys
import tempfile
import unittest

sys.path.insert(0, os.path.join(os.path.dirname(__file__), ".."))
import check_dist_republish as check  # noqa: E402


def tree(files, options):
    root = tempfile.mkdtemp()
    for path, product in files.items():
        os.makedirs(os.path.dirname(os.path.join(root, path)), exist_ok=True)
        with open(os.path.join(root, path), "w", encoding="utf-8") as f:
            json.dump({"product": product}, f)
    os.makedirs(os.path.join(root, ".github/workflows"))
    with open(os.path.join(root, check.WORKFLOW), "w", encoding="utf-8") as f:
        f.write(f"        options: [{', '.join(options)}]\n")
    return root


FILES = {"A/dist.json": "a", "P/dist-x64.json": "p-x64"}


class CheckDistRepublish(unittest.TestCase):
    def test_matching_lists_pass(self):
        self.assertEqual([], check.problems(tree(FILES, ["a", "p-x64"])))

    def test_a_product_missing_from_the_options_is_named(self):
        found = check.problems(tree(FILES, ["a"]))
        self.assertEqual(1, len(found))
        self.assertIn("p-x64", found[0])

    def test_an_option_without_a_dist_file_is_named(self):
        found = check.problems(tree(FILES, ["a", "p-x64", "gone"]))
        self.assertEqual(1, len(found))
        self.assertIn("gone", found[0])

    def test_the_repository_passes(self):
        self.assertEqual([], check.problems(os.path.dirname(os.path.dirname(os.path.dirname(os.path.abspath(__file__))))))


if __name__ == "__main__":
    unittest.main()
