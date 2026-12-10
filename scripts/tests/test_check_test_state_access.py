import os
import shutil
import sys
import tempfile
import unittest

sys.path.insert(0, os.path.join(os.path.dirname(__file__), ".."))
import check_test_state_access as check  # noqa: E402

THROUGH_PROVIDER = """using Npgsql;

public sealed class GroupTests
{
    [Fact]
    public void Two_instances_share_one_state()
    {
        using var db = TestStateDatabase.Create(TestEngines.AnyServer);
        using var connection = new NpgsqlConnection(db.RealConnection);
        var host = new NpgsqlConnectionStringBuilder(db.RealConnection).Host;
        NpgsqlConnection.ClearAllPools();
    }
}
"""
THROUGH_LIBRARY = """public sealed class GroupTests
{
    [Fact]
    public void Two_instances_share_one_state()
    {
        using var db = TestStateDatabase.Create(TestEngines.AnyServer);
        // not NpgsqlConnection: the library's connection works on every engine
        Assert.Equal(1L, Convert.ToInt64(db.Scalar("SELECT COUNT(*) FROM audit")));
        var host = db.Login.Host;
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
    }
}
"""
NO_LIBRARY = """public sealed class ReplicationTests
{
    [Fact]
    public void The_source_is_read()
    {
        using var source = new SqlConnection(Source);
        SqlConnection.ClearAllPools();
    }
}
"""
TEST = "Shared/tests/A.Tests/GroupTests.cs"


class CheckTestStateAccessTests(unittest.TestCase):
    def setUp(self):
        self.root = tempfile.mkdtemp()

    def tearDown(self):
        shutil.rmtree(self.root)

    def write(self, path, text):
        full = os.path.join(self.root, *path.split("/"))
        os.makedirs(os.path.dirname(full), exist_ok=True)
        with open(full, "w", encoding="utf-8") as f:
            f.write(text)

    def test_a_provider_type_on_a_test_database_and_a_pool_cleared_for_everyone_fail(self):
        self.write(TEST, THROUGH_PROVIDER)
        problems, _ = check.check(self.root, [TEST])
        self.assertIn("3 line(s)", problems[0])
        self.assertTrue(any(":9:" in p and "new NpgsqlConnection" in p for p in problems))
        self.assertTrue(any("ClearAllPools" in p for p in problems))

    def test_the_library_a_comment_and_sqlite_pools_pass(self):
        self.write(TEST, THROUGH_LIBRARY)
        self.assertEqual(([], []), check.check(self.root, [TEST]))

    def test_a_file_that_does_not_use_the_library_is_not_read(self):
        self.write(TEST, NO_LIBRARY)
        self.assertEqual(([], []), check.check(self.root, [TEST]))

    def test_the_library_s_own_tests_and_product_code_are_not_read(self):
        for path in ("Shared/tests/DbDataKit.Testing.State.Tests/EngineTests.cs", "Shared/src/DbDataKit.Testing.State/ServerTestEngines.cs"):
            self.write(path, THROUGH_PROVIDER)
            self.assertEqual(([], []), check.check(self.root, [path]))

    def test_the_baseline_allows_its_count_and_only_shrinks(self):
        self.write(TEST, THROUGH_PROVIDER)
        self.write(check.BASELINE, f"# why\n{TEST}: 3\n")
        problems, tolerated = check.check(self.root, [TEST])
        self.assertEqual([], problems)
        self.assertEqual(1, len(tolerated))
        self.write(check.BASELINE, f"{TEST}: 4\n")
        self.assertIn("lower it", check.check(self.root, [TEST])[0][0])
        self.write(TEST, THROUGH_LIBRARY)
        self.assertIn("delete its line", check.check(self.root, [TEST])[0][0])


if __name__ == "__main__":
    unittest.main()
