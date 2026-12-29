import os
import sys
import tempfile
import unittest

sys.path.insert(0, os.path.join(os.path.dirname(__file__), ".."))
import check_defined_sets as check  # noqa: E402


def constants(name, words):
    body = "".join(f'    public const string V{i} = "{w}";\n' for i, w in enumerate(words))
    return f"namespace DbDataKit;\n\npublic static class {name}\n{{\n{body}}}\n"


def mirror(name, words):
    return f"export const {name} = {{ {', '.join(f'v{i}: {w!r}' for i, w in enumerate(words))} }} as const\n"


KINDS = ["integration", "agent", "semantic-model", "data-source", "app", "report"]
PROJECTS = ["app", "build", "store", "sync", "integration"]
STATUSES = ["active", "paused", "stopped"]
STATES = ["draft", "approved", "done"]

DEFINITIONS = {
    check.PROJECT_KINDS_CS: constants("ProjectKindNames", PROJECTS),
    check.DEFINITION_KINDS_CS: constants("DefinitionKindNames", KINDS),
    check.STATUS_CS: constants("SubscriptionStatus", STATUSES),
    check.RELEASES_CS: constants("ReleaseStates", STATES),
    check.ROLES_CS: constants("OperationRoles", ["viewer", "admin"]),
    check.SERVICES_CS: constants("SuiteServices", []).replace("{\n", '{\n    public const string LinuxDataRoot = "/var/lib/dbdatakit";\n', 1),
    check.PROJECT_KINDS_TS: mirror("PROJECT_KIND", PROJECTS),
    check.DEFINITION_KINDS_TS: mirror("DEFINITION_KIND", KINDS),
    check.ROLES_TS: mirror("HOME_ROLE", ["viewer", "admin"]),
    check.STATUS_TS: mirror("SUBSCRIPTION_STATUS", STATUSES),
    check.RELEASES_TS: mirror("RELEASE_STATE", STATES),
}


def problems(files):
    root = tempfile.mkdtemp()
    for rel, text in {**DEFINITIONS, **files}.items():
        path = os.path.join(root, *rel.split("/"))
        os.makedirs(os.path.dirname(path), exist_ok=True)
        with open(path, "w", encoding="utf-8") as f:
            f.write(text)
    return check.check(root)


class CheckDefinedSets(unittest.TestCase):
    def assert_refused(self, path, line, word):
        found = problems({path: line + "\n"})
        self.assertEqual(1, len(found), found)
        self.assertTrue(found[0].startswith(f"{path}:1: "), found[0])
        self.assertIn(word, found[0])

    def test_the_definitions_and_their_mirrors_pass(self):
        self.assertEqual([], problems({}))

    def test_a_mirror_whose_words_differ_from_its_definition_is_refused(self):
        found = problems({check.PROJECT_KINDS_TS: mirror("PROJECT_KIND", PROJECTS[:-1])})
        self.assertEqual(1, len(found), found)
        self.assertIn("PROJECT_KIND", found[0])

    def test_a_copied_data_root_is_refused(self):
        self.assert_refused("Shared/src/A/B.cs", 'var d = "/var/lib/dbdatakit";', "LinuxDataRoot")
        self.assert_refused("Shared/src/A/B.cs", 'var d = $"/var/lib/dbdatakit/{name}";', "LinuxDataRoot")

    def test_the_sandbox_launchers_folder_is_not_the_data_root(self):
        self.assertEqual([], problems({"Shared/src/A/B.cs": 'var d = "/var/lib/dbdatakit-sandbox";\n'}))

    def test_a_copied_definition_kind_is_refused(self):
        self.assert_refused("Shared/src/A/B.cs", 'if (entry.Kind == "integration") return;', "DefinitionKindNames")
        self.assert_refused("Shared/src/A/B.cs", 'public const string ModelKind = "semantic-model";', "DefinitionKindNames")
        self.assert_refused("Shared/src/A/B.cs", 'var kinds = new[] { "semantic-model", "data-source" };', "DefinitionKindNames")
        self.assert_refused("Shared/web/console/src/a.ts", "const x = item.kind === 'data-source'", "DEFINITION_KIND")
        self.assert_refused("Shared/web/gateway/src/a.ts", "type K = 'semantic-model' | 'data-source'", "DEFINITION_KIND")

    def test_a_copied_project_kind_is_refused_where_kind_means_a_project(self):
        self.assert_refused("Shared/src/DbDataKit.Authoring.Server/A.cs", 'public string Name => "build";', "ProjectKindNames")
        self.assert_refused("DbDataWorkspace/src/W/A.cs", 'if (kind == "build") return;', "ProjectKindNames")
        self.assert_refused("Shared/web/workspace/src/A.tsx", "const x = kind === 'sync'", "PROJECT_KIND")
        self.assertEqual([], problems({"Shared/web/console/src/a.ts": "const x = kind === 'sync'\n"}))

    def test_a_copied_status_or_state_is_refused_in_delivery_and_releases(self):
        self.assert_refused("Shared/src/DbDataKit.Delivery/A.cs", 'store.SetStatus(id, "paused", null);', "SubscriptionStatus")
        self.assert_refused("DbDataKit/src/C/ReleaseX.cs", 'if (release.State == "draft") return;', "ReleaseStates")
        self.assert_refused("Shared/web/console/src/delivery.page.ts", "if (s.status === 'active') go()", "SUBSCRIPTION_STATUS")
        self.assert_refused("Shared/web/console/src/pages/ReleasesPage.tsx", "const x = r.state === 'draft'", "RELEASE_STATE")

    def test_a_copied_home_role_is_refused_in_the_packages_that_use_home_roles(self):
        self.assert_refused("Shared/web/shell/src/a.ts", "return status?.role !== 'viewer'", "HOME_ROLE")
        self.assert_refused("Shared/web/admin/src/a.tsx", "roles.includes('admin')", "HOME_ROLE")

    def test_comments_tests_and_test_support_may_spell_a_word(self):
        self.assertEqual([], problems({
            "Shared/src/A/B.cs": '// entry.Kind == "integration"\n/// <c>"/var/lib/dbdatakit"</c>\n',
            "Shared/tests/A.Tests/B.cs": 'var d = "/var/lib/dbdatakit";\n',
            "Shared/web/shell/src/a.test.ts": "const r = 'viewer'\n",
            "Shared/web/visuals/src/a.testing.ts": "const x = kind === 'data-source'\n",
        }))


if __name__ == "__main__":
    unittest.main()
