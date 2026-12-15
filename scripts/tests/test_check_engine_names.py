import os
import sys
import tempfile
import unittest

sys.path.insert(0, os.path.join(os.path.dirname(__file__), ".."))
import check_engine_names as check  # noqa: E402

CONSTANTS = '''namespace DbDataKit.Dialect;

public static class EngineNames
{
    public const string SqlServer = "sqlserver";
    public const string Postgres = "postgres";

    public static IReadOnlyDictionary<string, string> Aliases { get; } = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
    {
        ["mssql"] = SqlServer,
        ["postgresql"] = Postgres,
    };
}

public static class PostgresDefaults
{
    public const string Database = "postgres";
}
'''


def tree(files):
    root = tempfile.mkdtemp()
    files = {check.CONSTANTS: CONSTANTS, **files}
    for rel, text in files.items():
        path = os.path.join(root, *rel.split("/"))
        os.makedirs(os.path.dirname(path), exist_ok=True)
        with open(path, "w", encoding="utf-8") as f:
            f.write(text)
    return root


class CheckEngineNames(unittest.TestCase):
    def problems(self, files):
        return check.check(tree(files))

    def test_the_names_and_aliases_are_read_from_the_class_of_the_constants_only(self):
        names, aliases = check.read_names(tree({}))
        self.assertEqual({"sqlserver": "SqlServer", "postgres": "Postgres"}, names)
        self.assertEqual({"mssql": "SqlServer", "postgresql": "Postgres"}, aliases)

    def test_a_name_in_product_code_is_refused_with_its_file_line_and_constant(self):
        problems = self.problems({"Shared/src/DbDataKit.X/A.cs": 'class A\n{\n    bool Server(string e) => e == "sqlserver";\n}\n'})
        self.assertEqual(1, len(problems), problems)
        self.assertTrue(problems[0].startswith('Shared/src/DbDataKit.X/A.cs:3: "sqlserver" spells an engine name; use EngineNames.SqlServer'), problems[0])

    def test_an_alias_is_refused_and_the_message_names_the_alias_table(self):
        problems = self.problems({"DbDataGateway/src/G/B.cs": 'var x = new[] { "mssql" };\n'})
        self.assertEqual(1, len(problems), problems)
        self.assertIn("EngineNames.Aliases", problems[0])

    def test_every_product_folder_is_product_code(self):
        for path in ("DbDataKit/src/DbDataKit.Server/A.cs", "DbDataRunner/src/R/A.cs", "Shared/src/DbDataKit.Transfer.Conformance/A.cs"):
            with self.subTest(path):
                self.assertEqual(1, len(self.problems({path: 'var e = "postgres";\n'})))

    def test_there_is_no_exception_for_a_file_of_product_code(self):
        # only the file of the constants spells the names; the same text anywhere else under src is refused
        self.assertEqual(1, len(self.problems({"Shared/src/DbDataKit.Dialect.Abstractions/Other.cs": 'const string X = "postgres";\n'})))

    def test_tests_and_test_support_libraries_are_not_checked(self):
        self.assertEqual([], self.problems({
            "Shared/tests/DbDataKit.X.Tests/A.cs": 'var e = "mssql";\n',
            "DbDataGateway/tests/G.Tests/A.cs": 'var e = "sqlserver";\n',
            "Shared/src/DbDataKit.Testing.State.Core/A.cs": 'var profile = "postgres";\n',
            "Shared/src/DbDataKit.Jobs.Testing/A.cs": 'var e = "sqlserver";\n',
            "DbDataBuild/spike/S/A.cs": 'var e = "sqlserver";\n',
        }))

    def test_words_for_people_longer_strings_and_other_cases_pass(self):
        self.assertEqual([], self.problems({"Shared/src/X/A.cs": (
            'var a = "SQL Server"; var b = "engine: sqlserver"; var c = "Postgres"; var d = "sqlserver2025"; var e = "pg_catalog";\n'
            'var f = $"{name}: sqlserver"; var g = "postgres\\"";\n')}))

    def test_comments_and_other_kinds_of_string_are_skipped(self):
        self.assertEqual([], self.problems({"Shared/src/X/A.cs": (
            '// "sqlserver" in a comment\n'
            '/* "postgres" in a block\n   "mssql" */\n'
            '/// <summary>"sqlserver" or "postgres".</summary>\n'
            'var v = @"sqlserver"; var w = @"a ""postgres"" b";\n'
            'var r = """\n  engine: "sqlserver"\n  """;\n'
            'var u = "sqlserver"u8;\n'
            "var q = '\"'; var s = \"x\";\n")}))

    def test_a_name_in_the_hole_of_an_interpolated_string_is_found_on_its_line(self):
        problems = self.problems({"Shared/src/X/A.cs": 'var a = 1;\nvar t = $"the {(e == "postgres" ? "PostgreSQL" : "x"):N0} {{sqlserver}}";\n'})
        self.assertEqual(['Shared/src/X/A.cs:2: "postgres" spells an engine name; use EngineNames.Postgres'],
                         [p.split(" (")[0] for p in problems])

    def test_a_verbatim_interpolated_string_reads_its_holes(self):
        problems = self.problems({"Shared/src/X/A.cs": 'var t = $@"a ""b"" {Pick("sqlserver")}";\n'})
        self.assertEqual(1, len(problems), problems)

    def test_the_file_of_the_constants_is_not_checked(self):
        self.assertEqual([], self.problems({}))

    def test_line_numbers_count_lines_inside_skipped_strings_and_comments(self):
        text = 'var r = """\none\ntwo\n""";\n/*\n\n*/\nvar e = "sqlserver";\n'
        problems = self.problems({"Shared/src/X/A.cs": text})
        self.assertTrue(problems[0].startswith("Shared/src/X/A.cs:8: "), problems)


if __name__ == "__main__":
    unittest.main()
