import os
import shutil
import sys
import tempfile
import unittest

sys.path.insert(0, os.path.join(os.path.dirname(__file__), ".."))
import check_workflow_list as check  # noqa: E402

DOC = """# CI lessons

### The workflows

| Workflow (file) | Starts on | What it does |
| --- | --- | --- |
| **Pull request** (`pull-request.yml`) | a pull request | everything |
| **Gone** (`gone.yml`) | never | nothing |

### Which changes start which workflow

`elsewhere.yml` is named outside the table.
"""


class CheckWorkflowList(unittest.TestCase):
    def problems(self, workflows, doc=DOC):
        root = tempfile.mkdtemp()
        self.addCleanup(shutil.rmtree, root, True)
        os.makedirs(os.path.join(root, ".github", "workflows"))
        os.makedirs(os.path.join(root, "docs"))
        for name in workflows:
            open(os.path.join(root, ".github", "workflows", name), "w").close()
        with open(os.path.join(root, "docs", "ci-lessons.md"), "w", encoding="utf-8") as f:
            f.write(doc)
        return check.check(root)

    def test_a_workflow_missing_from_the_table_and_a_row_for_a_gone_one_are_named(self):
        found = self.problems(["pull-request.yml", "elsewhere.yml"])
        self.assertEqual(2, len(found))
        self.assertIn(".github/workflows/elsewhere.yml: not in the table", found[0])
        self.assertIn("names gone.yml", found[1])

    def test_a_table_that_names_every_workflow_passes(self):
        self.assertEqual([], self.problems(["pull-request.yml", "gone.yml"]))

    def test_a_doc_without_the_section_fails(self):
        self.assertEqual(1, len(self.problems(["pull-request.yml"], "# CI lessons\n")))


if __name__ == "__main__":
    unittest.main()
