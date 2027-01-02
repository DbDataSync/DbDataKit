import os
import sys
import tempfile
import unittest

sys.path.insert(0, os.path.join(os.path.dirname(__file__), ".."))
import check_state_tables as check  # noqa: E402

ROOT = os.path.dirname(os.path.dirname(os.path.dirname(os.path.abspath(__file__))))


def tree(sources, listing):
    root = tempfile.mkdtemp()
    for rel, text in sources.items():
        path = os.path.join(root, rel)
        os.makedirs(os.path.dirname(path), exist_ok=True)
        with open(path, "w", encoding="utf-8") as f:
            f.write(text)
    os.makedirs(os.path.join(root, "scripts"), exist_ok=True)
    with open(os.path.join(root, check.LIST), "w", encoding="utf-8") as f:
        f.write(listing)
    return root


MODULE = 'new("demo", [ """\nCREATE TABLE {table:run} (id {{key}});\nCREATE TABLE {table:choice} (id {{key}});\n""" ]);'


class StateTablesTests(unittest.TestCase):
    def test_the_repository_keeps_no_configuration_in_a_state_table_beyond_the_known_ones(self):
        self.assertEqual([], check.check(ROOT))

    def test_no_setting_the_rule_calls_configuration_is_kept_in_a_state_table(self):
        created = check.created_tables(ROOT)
        tables = {table for _, table in created}
        # the posture choices and the bindings the console and the Runner kept in their state are dropped: they are fields of the bindings files
        for gone in ("posture_choice", "definition_binding", "outbound_list", "alert_rule", "evaluation_minimum"):
            self.assertNotIn(gone, tables)
        listed, _ = check.listed_tables(ROOT)
        configuration = {key for key, (kind, _) in listed.items() if kind == "configuration"}
        self.assertEqual(set(), configuration)
        self.assertEqual(set(), check.KNOWN_CONFIGURATION)

    def test_a_table_the_list_does_not_name_fails_naming_the_file_and_the_table(self):
        root = tree({"src/Demo.cs": MODULE}, "src/Demo.cs run history a run\n")
        problems = check.check(root)
        self.assertEqual(1, len(problems))
        self.assertIn("src/Demo.cs creates the state table 'choice'", problems[0])

    def test_a_table_listed_as_configuration_fails_and_a_dropped_one_needs_no_line(self):
        dropped = MODULE.replace('""" ]', '""", """\nDROP TABLE {table:choice};\n""" ]')
        self.assertEqual([], check.check(tree({"src/Demo.cs": dropped}, "src/Demo.cs run history a run\n")))
        problems = check.check(tree({"src/Demo.cs": MODULE}, "src/Demo.cs run history a run\nsrc/Demo.cs choice configuration what a person chose\n"))
        self.assertEqual(1, len(problems))
        self.assertIn("holds configuration", problems[0])

    def test_a_table_made_again_after_its_drop_needs_its_line(self):
        again = MODULE.replace('""" ]', '""", """\nDROP TABLE {table:choice};\n""", """\nCREATE TABLE {table:choice} (id {{key}});\n""" ]')
        problems = check.check(tree({"src/Demo.cs": again}, "src/Demo.cs run history a run\n"))
        self.assertEqual(1, len(problems))
        self.assertIn("src/Demo.cs creates the state table 'choice'", problems[0])

    def test_a_line_for_a_table_that_is_gone_or_with_an_unknown_kind_fails(self):
        problems = check.check(tree({"src/Demo.cs": MODULE}, "src/Demo.cs run history a run\nsrc/Demo.cs choice setting a choice\nsrc/Demo.cs old history gone\n"))
        self.assertTrue(any("'setting' is not a kind" in p for p in problems))
        self.assertTrue(any("does not create the table 'old'" in p for p in problems))


if __name__ == "__main__":
    unittest.main()
