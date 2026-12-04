import os
import shutil
import sys
import tempfile
import unittest

sys.path.insert(0, os.path.join(os.path.dirname(__file__), ".."))
import check_module_references as check  # noqa: E402

REPO = os.path.dirname(os.path.dirname(os.path.dirname(os.path.abspath(__file__))))

POLICY = """
public sealed class ModuleReferencePolicy
{
    public static readonly IReadOnlySet<string> DefaultForbiddenProjects = new HashSet<string>(StringComparer.Ordinal)
    {
        "DbDataKit.Connections.Postgres", "DbDataKit.Semantic.Connections",
    };

    public static readonly IReadOnlySet<string> DefaultForbiddenDirectProjects = new HashSet<string>(DefaultForbiddenProjects, StringComparer.Ordinal) { "DbDataKit.Connections" };

    public static readonly IReadOnlyList<string> DefaultForbiddenTokens =
    [
        "SqlConnection", "QisEngine",
    ];
}
"""

TESTS = """
    private static readonly string[] Modules =
    [
        "Clean", "ViaLibrary",
    ];
    private static readonly string[] Core = ["Serving.Abstractions"];
    private static readonly string[] Clients = ["Caller"];
        var servingLibraries = new[] { "Serving.Abstractions" };
"""


def write(root, rel, text):
    path = os.path.join(root, rel)
    os.makedirs(os.path.dirname(path), exist_ok=True)
    with open(path, "w", encoding="utf-8") as f:
        f.write(text)


def project(root, name, *references):
    write(root, f"Shared/src/DbDataKit.{name}/DbDataKit.{name}.csproj",
          '<Project Sdk="Microsoft.NET.Sdk"><ItemGroup>' + "".join(references) + "</ItemGroup></Project>")


def shared(name):
    return f'<DbDataKitReference Include="{name}" />'


class ModuleReferencesTests(unittest.TestCase):
    def setUp(self):
        self.root = tempfile.mkdtemp(prefix="module-refs-")
        self.addCleanup(shutil.rmtree, self.root, ignore_errors=True)
        write(self.root, check.POLICY, POLICY)
        write(self.root, check.TESTS, TESTS)
        project(self.root, "Serving.Abstractions")
        project(self.root, "Connections")
        project(self.root, "Connections.Postgres", shared("Connections"))
        project(self.root, "Clean", shared("Serving.Abstractions"), shared("Lineage"))
        project(self.root, "Lineage", shared("Connections"))

    def test_the_repository_passes(self):
        self.assertEqual([], check.check(REPO))

    def test_the_lists_are_read_from_the_csharp_rule_and_its_test(self):
        policy = check.load_policy(REPO)
        self.assertIn("DbDataKit.Connections.DuckDb", policy.forbidden)
        self.assertIn("DbDataKit.Connections", policy.forbidden_direct)
        self.assertTrue(policy.forbidden <= policy.forbidden_direct)
        self.assertIn("SqlConnection", policy.tokens)
        self.assertIn("Views", policy.modules)
        self.assertIn("Serving.Semantic", policy.core)
        self.assertIn("Serving.Abstractions", policy.serving_libraries)
        self.assertIn("Build.Commands", policy.clients)

    def test_a_module_that_reaches_a_provider_through_another_library_is_refused_naming_the_path(self):
        project(self.root, "Library", shared("Connections.Postgres"))
        project(self.root, "ViaLibrary", '<ProjectReference Include="..\\DbDataKit.Library\\DbDataKit.Library.csproj" />')

        problems = check.check(self.root)

        self.assertEqual([
            "DbDataKit.ViaLibrary: project: references DbDataKit.Connections.Postgres (DbDataKit.ViaLibrary -> DbDataKit.Library -> DbDataKit.Connections.Postgres), "
            "which opens a data source; read through IServingQueries or IServingEntities instead",
        ], problems)

    def test_a_module_that_does_not_reach_a_provider_passes_even_when_a_library_it_uses_reaches_the_registry(self):
        project(self.root, "ViaLibrary", shared("Serving.Abstractions"))

        self.assertEqual([], check.check(self.root))

    def test_a_module_that_references_the_registry_itself_is_refused(self):
        project(self.root, "ViaLibrary", shared("Connections"))

        self.assertEqual(["DbDataKit.ViaLibrary: project: references DbDataKit.Connections (DbDataKit.ViaLibrary -> DbDataKit.Connections), "
                          "which opens a data source; read through IServingQueries or IServingEntities instead"], check.check(self.root))

    def test_a_module_whose_source_opens_a_connection_is_refused_and_words_in_comments_and_strings_are_not(self):
        project(self.root, "ViaLibrary", shared("Serving.Abstractions"))
        folder = "Shared/src/DbDataKit.ViaLibrary"
        write(self.root, f"{folder}/Rogue/Direct.cs", "class R { void M(string s) { var c = new Microsoft.Data.SqlClient.SqlConnection(s); var e = new QisEngine(); } }")
        write(self.root, f"{folder}/Words.cs",
              'class W { /* an SqlConnection */ const string M = "no SqlConnection here"; const string R = """QisEngine"""; /// <summary>QisEngine</summary>\n void A() { } }')
        write(self.root, f"{folder}/obj/Generated.cs", "class G { SqlConnection c; }")

        self.assertEqual(["DbDataKit.ViaLibrary: source: Rogue/Direct.cs uses QisEngine, SqlConnection, which runs a statement against a data source or scans one; "
                          "ask IServingQueries or IServingEntities"], check.check(self.root))

    def test_a_missing_module_project_and_an_unclassified_serving_project_fail(self):
        project(self.root, "Unlisted", shared("Serving.Abstractions"))

        problems = check.check(self.root)

        self.assertTrue(any(p.startswith("ViaLibrary: the module project") for p in problems), problems)
        self.assertTrue(any(p.startswith("DbDataKit.Unlisted reference a serving library") for p in problems), problems)

    def test_a_client_that_references_a_serving_library_is_classified(self):
        project(self.root, "Caller", shared("Serving.Abstractions"), shared("Connections.Postgres"))
        project(self.root, "ViaLibrary", shared("Serving.Abstractions"))

        self.assertEqual([], check.check(self.root))

    def test_a_list_that_is_gone_from_the_csharp_file_fails_naming_the_file(self):
        write(self.root, check.POLICY, POLICY.replace("DefaultForbiddenTokens", "Tokens"))

        self.assertEqual(1, len(check.check(self.root)))
        self.assertIn(check.POLICY + ": the list DefaultForbiddenTokens was not found", check.check(self.root)[0])


if __name__ == "__main__":
    unittest.main()
