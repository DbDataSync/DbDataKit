import os
import unittest

ROOT = os.path.dirname(os.path.dirname(os.path.dirname(os.path.abspath(__file__))))


def read(rel):
    with open(os.path.join(ROOT, rel), encoding="utf-8") as f:
        return f.read()


class SkipJdbcTests(unittest.TestCase):
    """docs/testing-environment.md, "Building with JDBC": the projects it names keep their SkipJdbc conditions."""

    def test_the_root_props_turn_the_environment_variable_into_the_property(self):
        text = read("Directory.Build.props")
        self.assertIn("DBDATAKIT_TEST_SKIP_JDBC", text)
        self.assertIn("<SkipJdbc ", text)

    def test_jdbc_is_off_unless_turned_on(self):
        text = read("Directory.Build.props")
        self.assertIn("<SkipJdbc Condition=\"'$(SkipJdbc)'==''\">true</SkipJdbc>", text)
        self.assertIn("'$(DBDATAKIT_TEST_SKIP_JDBC)'=='false'", text)

    def test_the_jdbc_references_are_conditional(self):
        for rel in (
            "Shared/src/DbDataKit.Sync.Engine/DbDataKit.Sync.Engine.csproj",
            "Shared/tests/DbDataKit.Sync.Drivers.Jdbc.Tests/DbDataKit.Sync.Drivers.Jdbc.Tests.csproj",
        ):
            with self.subTest(rel):
                text = read(rel)
                self.assertRegex(
                    text,
                    r'<ProjectReference Condition="\'\$\(SkipJdbc\)\' != \'true\'" Include="[^"]*DbDataKit\.Sync\.Drivers\.Jdbc\.csproj"',
                )

    def test_ikvm_is_only_referenced_when_not_skipped(self):
        for rel in (
            "Shared/src/DbDataKit.Sync.Drivers.Jdbc/DbDataKit.Sync.Drivers.Jdbc.csproj",
            "Shared/tests/DbDataKit.Sync.Drivers.Jdbc.Tests/DbDataKit.Sync.Drivers.Jdbc.Tests.csproj",
        ):
            with self.subTest(rel):
                text = read(rel)
                self.assertRegex(text, r'<PackageReference Condition="\'\$\(SkipJdbc\)\' != \'true\'" Include="IKVM"')

    def test_the_ikvm_runtime_test_is_built_only_with_jdbc_on(self):
        text = read("Shared/tests/DbDataKit.Sync.Drivers.Descriptor.Tests/DbDataKit.Sync.Drivers.Descriptor.Tests.csproj")
        self.assertRegex(text, r'<ItemGroup Condition="\'\$\(SkipJdbc\)\' == \'true\'">\s*<Compile Remove="DriverLibrariesPartTests\.Ikvm\.cs"')


if __name__ == "__main__":
    unittest.main()
