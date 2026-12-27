import os
import shutil
import sys
import tempfile
import unittest

sys.path.insert(0, os.path.join(os.path.dirname(__file__), ".."))
import check_test_doc_reads  # noqa: E402

PROJECT = "Shared/tests/DbDataKit.A.Tests/DbDataKit.A.Tests.csproj"
ROOT_FINDER = 'var d = new DirectoryInfo(AppContext.BaseDirectory).Parent;\n'


class CheckTestDocReadsTests(unittest.TestCase):
    def check(self, source, items="", docs=("docs/a.md", "docs/b.md", "Shared/README.md")):
        root = tempfile.mkdtemp()
        self.addCleanup(shutil.rmtree, root)
        files = {
            "DbDataKit.slnx": f'<Solution>\n  <Project Path="{PROJECT}" />\n</Solution>\n',
            PROJECT: f"<Project>\n  <ItemGroup>\n{items}  </ItemGroup>\n</Project>\n",
            "Shared/tests/DbDataKit.A.Tests/T.cs": source,
            **{d: "# A\n" for d in docs},
        }
        for rel, text in files.items():
            path = os.path.join(root, rel)
            os.makedirs(os.path.dirname(path), exist_ok=True)
            with open(path, "w", encoding="utf-8") as f:
                f.write(text)
        return check_test_doc_reads.check(root)

    def item(self, path):
        return f'    <TestReadsDoc Include="..\\..\\..\\{path}" />\n'

    def test_a_document_read_and_not_declared_is_named(self):
        problems = self.check(ROOT_FINDER + 'File.ReadAllText(Path.Combine(root, "docs", "a.md"));\n')
        self.assertEqual(2, len(problems))
        self.assertTrue(any('"a.md"' in p and PROJECT in p for p in problems))

    def test_a_declared_document_passes(self):
        source = ROOT_FINDER + 'var p = Path.Combine(root, "docs", "a.md"); var link = "../docs/a.md";\n'
        self.assertEqual([], self.check(source, self.item("docs\\a.md")))

    def test_declaring_another_document_is_not_enough(self):
        self.assertEqual(1, len(self.check(ROOT_FINDER + 'Read("a.md");\n', self.item("docs\\b.md"))))

    def test_every_page_of_a_folder_needs_a_wildcard(self):
        source = ROOT_FINDER + 'Directory.GetFiles(docs, "*.md");\n'
        self.assertEqual(1, len(self.check(source, self.item("docs\\a.md"))))
        self.assertEqual([], self.check(source, self.item("docs\\*.md")))

    def test_a_folder_named_docs_needs_an_item_in_one(self):
        self.assertEqual(1, len(self.check(ROOT_FINDER + 'Path.Combine(root, "docs", page);\n')))

    def test_temporary_files_and_comments_are_not_reads(self):
        source = ROOT_FINDER + '// see "a.md"\nFile.WriteAllText(Path.Combine(temp, "notes.md"), "see https://x/a.md is //");\n'
        self.assertEqual([], self.check(source))
        self.assertEqual([], self.check('var name = "a.md";\n'))      # it never looks for the repository

    def test_an_item_that_matches_no_file_is_named(self):
        problems = self.check("", self.item("docs\\gone.md"))
        self.assertIn("matches no file", problems[0])


if __name__ == "__main__":
    unittest.main()
