import os
import re
import unittest

ROOT = os.path.abspath(os.path.join(os.path.dirname(__file__), "..", ".."))
OLD = re.compile(r"\bsandbox runs?\b", re.IGNORECASE)  # the words; the former verb `require-sandbox-run` is named where it still works
# release notes name the old word on purpose, to say what changed
EXEMPT = ("docs/release-notes-pending.md", "docs/release-notes/", "docs/releases.md", "docs/ci-lessons.md")


def doc_files():
    """The product docs: docs/ and every README.md and docs folder of a product, without the release history."""
    for base, dirs, names in os.walk(ROOT):
        dirs[:] = [d for d in dirs if d not in {".git", "node_modules", "bin", "obj", "planning"}]
        for name in names:
            if not name.endswith(".md"):
                continue
            rel = os.path.relpath(os.path.join(base, name), ROOT).replace(os.sep, "/")
            if rel.startswith(EXEMPT) or not (rel.startswith("docs/") or name == "README.md" or "/docs/" in rel):
                continue
            yield rel


class TrialRunWordTests(unittest.TestCase):
    def test_no_doc_calls_a_run_in_another_channel_a_sandbox_run(self):
        # a run that succeeded in a channel that is not production is a trial run; "sandbox" names the container author code runs in
        found = []
        for rel in doc_files():
            with open(os.path.join(ROOT, rel), encoding="utf-8", errors="replace") as f:
                for number, line in enumerate(f, 1):
                    if OLD.search(line):
                        found.append(f"{rel}:{number}")
        self.assertEqual([], found, "these docs say 'sandbox run'; write 'trial run'")


if __name__ == "__main__":
    unittest.main()
