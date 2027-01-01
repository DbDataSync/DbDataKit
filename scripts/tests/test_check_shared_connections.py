import os
import sys
import tempfile
import unittest

sys.path.insert(0, os.path.join(os.path.dirname(__file__), ".."))
import check_shared_connections as check  # noqa: E402


def tree(files):
    root = tempfile.mkdtemp(prefix="shared-connections-")
    for rel, text in files.items():
        path = os.path.join(root, *rel.split("/"))
        os.makedirs(os.path.dirname(path), exist_ok=True)
        with open(path, "w", encoding="utf-8") as f:
            f.write(text)
    return root


class CheckSharedConnections(unittest.TestCase):
    def test_the_repository_is_clean(self):
        root = os.path.dirname(os.path.dirname(os.path.dirname(os.path.abspath(__file__))))
        self.assertEqual([], check.check(root))

    def test_a_build_or_sync_file_that_makes_its_own_connection_is_named_with_its_line(self):
        problems = check.check(tree({
            "Shared/src/DbDataKit.Build.Execution/Opener.cs": "class A {\n  var c = new DuckDBConnection(builder.ConnectionString);\n}\n",
            "Shared/src/DbDataKit.Sync.Drivers.MsSql/Driver.cs": "var c = new Microsoft.Data.SqlClient.SqlConnection(text);\n",
            "DbDataSync/src/DbDataSync.Cli/Probe.cs": "var c = factory.CreateConnection();\n",
            "DbDataBuild/src/DbDataBuild.Cli/Flight.cs": "var c = new FlightSqlConnection(settings, render);\nvar s = NpgsqlDataSource.Create(cs);\n",
        }))
        self.assertEqual(["DbDataBuild/src/DbDataBuild.Cli/Flight.cs:1", "DbDataBuild/src/DbDataBuild.Cli/Flight.cs:2",
                          "DbDataSync/src/DbDataSync.Cli/Probe.cs:1", "Shared/src/DbDataKit.Build.Execution/Opener.cs:2",
                          "Shared/src/DbDataKit.Sync.Drivers.MsSql/Driver.cs:1"],
                         [":".join(p.split(":")[:2]) for p in problems])

    def test_an_in_memory_duckdb_a_comment_another_product_and_an_allowed_file_pass(self):
        root = tree({
            "Shared/src/DbDataKit.Build.Sample/Run.cs": 'using var db = new DuckDBConnection("DataSource=:memory:");\n// new SqlConnection(x) in a comment\n',
            "Shared/src/DbDataKit.Gateway.Sql/Open.cs": "var c = new SqlConnection(text);\n",
            "Shared/src/DbDataKit.Sync.Drivers.Generic/GenericDriver.cs": "var c = Spec.ProviderFactory.CreateConnection();\n",
        })
        self.assertEqual([], check.check(root))

    def test_a_file_duckdb_is_not_an_in_memory_one(self):
        root = tree({"Shared/src/DbDataKit.Sync.Verification/Q.cs": 'using var db = new DuckDBConnection("DataSource=" + path);\n'})
        self.assertEqual(1, len(check.check(root)))


if __name__ == "__main__":
    unittest.main()
