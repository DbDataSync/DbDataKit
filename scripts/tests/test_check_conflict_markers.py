import os
import sys
import tempfile
import unittest

sys.path.insert(0, os.path.join(os.path.dirname(__file__), ".."))
import check_conflict_markers as check  # noqa: E402

# the markers spelled in parts, so this file holds none
START = "<" * 7
END = ">" * 7


def tree(files):
    root = tempfile.mkdtemp(prefix="conflict-markers-")
    for rel, text in files.items():
        path = os.path.join(root, rel)
        os.makedirs(os.path.dirname(path), exist_ok=True)
        with open(path, "wb") as f:
            f.write(text if isinstance(text, bytes) else text.encode("utf-8"))
    return root


class CheckConflictMarkers(unittest.TestCase):
    def test_the_repository_is_clean(self):
        root = os.path.dirname(os.path.dirname(os.path.dirname(os.path.abspath(__file__))))
        self.assertEqual([], check.check(root))

    def test_a_committed_conflict_is_named_by_its_file_and_lines(self):
        problems = check.check(tree({"docs/notes.md": f"# Notes\n{START} HEAD\nours\n=======\ntheirs\n{END} origin/dev\n"}))
        self.assertEqual(2, len(problems), problems)
        self.assertTrue(problems[0].startswith("docs/notes.md:2: "), problems[0])
        self.assertTrue(problems[1].startswith("docs/notes.md:6: "), problems[1])

    def test_a_heading_underline_a_quoted_marker_and_a_binary_file_pass(self):
        problems = check.check(tree({
            "a.md": "Title\n=======\n\ntext\n",
            "b.md": f"git writes `{START} HEAD` at the start of a line\n    {END} indented\n",
            "c.bin": f"{START} HEAD\n".encode("utf-8") + b"\0",
        }))
        self.assertEqual([], problems)


if __name__ == "__main__":
    unittest.main()
