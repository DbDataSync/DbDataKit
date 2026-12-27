import os
import sys
import tempfile
import unittest

sys.path.insert(0, os.path.join(os.path.dirname(__file__), ".."))
import check_decision_text as check  # noqa: E402


def tree(files):
    root = tempfile.mkdtemp()
    for rel, text in files.items():
        path = os.path.join(root, *rel.split("/"))
        os.makedirs(os.path.dirname(path), exist_ok=True)
        with open(path, "w", encoding="utf-8") as f:
            f.write(text)
    return root


class CheckDecisionText(unittest.TestCase):
    def problems(self, files):
        return check.check(tree(files))

    def assertRefused(self, path, text, line, fragment):
        problems = self.problems({path: text})
        self.assertEqual(1, len(problems), problems)
        self.assertTrue(problems[0].startswith(f"{path}:{line}: "), problems[0])
        self.assertIn(fragment, problems[0])

    def test_a_decision_table_in_the_docs_is_refused_naming_its_header_line(self):
        text = "# Catalog\n\nThe limits.\n\n| Ossie today | Limit for us | Decision |\n| --- | --- | --- |\n| a | b | c |\n"
        self.assertRefused("docs/semantic/catalog.md", text, 5, "a decision table")

    def test_a_bold_or_plural_decision_header_is_a_decision_table_too(self):
        self.assertRefused("docs/a.md", "| Id | **Decisions** |\n|:---|---:|\n| D1 | x |\n", 1, "a decision table")
        self.assertRefused("docs/a.md", "| Decided | What |\n| --- | --- |\n", 1, "a decision table")

    def test_a_table_that_only_mentions_decisions_or_a_row_that_says_decision_passes(self):
        text = ("| Concern | Where |\n| --- | --- |\n| Decision | open-questions.md |\n\n"
                "| What | Holds |\n| --- | --- |\n| past decisions | the knowledge base |\n")
        self.assertEqual([], self.problems({"docs/a.md": text}))

    def test_a_header_without_its_separator_is_not_a_table(self):
        self.assertEqual([], self.problems({"docs/a.md": "| Decision |\nnot a separator\n"}))

    def test_decided_by_the_owner_is_refused_in_the_docs(self):
        self.assertRefused("docs/install.md", "Intro.\n**Decided (owner, 2026-11-02):** keep it.\n", 2, "\"Decided (owner\"")

    def test_an_owner_and_a_date_is_refused_with_or_without_the_comma(self):
        self.assertRefused("docs/a.md", "Libraries live under Shared (owner, 2026-11-16).\n", 1, "(owner, 2026-11-16)")
        self.assertRefused("docs/a.md", "Refused (owner 2026-11-15).\n", 1, "(owner 2026-11-15)")

    def test_default_taken_is_refused(self):
        self.assertRefused("docs/a.md", "Default taken: 1000 entries.\n", 1, "\"Default taken\"")

    def test_the_phrases_are_refused_in_code_too(self):
        self.assertRefused("Shared/src/X/A.cs", "// Default taken (owner not asked): the last 1000 entries\n", 1, "\"Default taken\"")
        self.assertRefused("DbDataGateway/src/G/B.cs", "class B {}\n// QR6 (owner, 2026-11-12): reads only\n", 2, "(owner, 2026-11-12)")

    def test_a_decision_id_of_the_deleted_plans_is_refused_in_code(self):
        self.assertRefused("Shared/src/X/A.cs", "/// The serving policy (plan 13c D19): a publish replaces it.\n", 1, "\"13c D19\"")
        self.assertRefused("Shared/web/v/links.ts", " * What an export draws (DBD-37, decision D9).\n", 1, "\"decision D9\"")
        self.assertRefused("DbDataBuild/schemas/c.schema.json", '{"description": "see Decision D3"}\n', 1, "\"Decision D3\"")

    def test_the_message_for_a_decision_id_names_the_design_pointer(self):
        problems = self.problems({"Shared/src/X/A.cs": "// (13c D31)\n"})
        self.assertIn("Design: docs/<path>.md#<anchor>", problems[0])

    def test_a_decision_id_in_markdown_or_a_lone_d_number_passes(self):
        files = {
            "DbDataWorkspace/README.md": "The Workspace (decision D8).\n",
            "docs/a.md": "A refusal (decision D8) in a doc is the old plan check's.\n",
            "Shared/src/X/A.cs": "// D8 alone, 113c D19, v13c D1 and a decision D are not ids\nvar decisionD8 = 1;\n",
        }
        self.assertEqual([], self.problems(files))

    def test_planning_the_history_and_formats_json_are_left_out(self):
        files = {
            "planning/X.md": "| Decision | State |\n| --- | --- |\nDecided (owner, 2026-11-02)\n",
            "planning/wip/X/X-1.md": "Default taken\n",
            "docs/releases.md": "Changed (owner, 2026-11-02).\n",
            "docs/release-notes-pending.md": "Default taken\n",
            "docs/release-notes/1.0.md": "Decided (owner\n",
            "docs/ci-lessons.md": "| a | b (owner, 2026-11-08) | c |\n",
            "docs/ci-flakes.md": "Default taken\n",
            "docs/ci-failures.md": "Default taken\n",
            "docs/formats.json": '{"note": "open again (owner, 2026-12-22)"}\n',
        }
        self.assertEqual([], self.problems(files))

    def test_markdown_outside_the_docs_is_left_out(self):
        files = {"CLAUDE.md": "**Reusable libraries live under `Shared/` (owner, 2026-11-16).**\n", "DbDataBuild/DESIGN.md": "Default taken\n"}
        self.assertEqual([], self.problems(files))

    def test_the_checks_that_hold_the_patterns_are_left_out(self):
        files = {path: "decision D8, 13c D19, Default taken\n" for path in check.PATTERN_HOLDERS}
        self.assertEqual([], self.problems(files))

    def test_a_file_that_is_not_text_is_skipped(self):
        root = tree({})
        os.makedirs(os.path.join(root, "docs"))
        with open(os.path.join(root, "docs", "logo.png"), "wb") as f:
            f.write(b"\x89PNG\xff\xfe Default taken")
        self.assertEqual([], check.check(root))

    def test_main_fails_with_the_count_and_passes_with_its_line(self):
        root = tree({"docs/a.md": "Default taken\n"})
        self.assertEqual(1, check.main(["check", root]))
        self.assertEqual(0, check.main(["check", tree({"docs/a.md": "fine\n"})]))


if __name__ == "__main__":
    unittest.main()
