using DbDataKit.Secrets;
using DbDataKit.State;

namespace DbDataKit.Testing.State.Tests;

public sealed class TestStateDatabaseTests
{
    [Theory]
    [MemberData(nameof(TestEngines.All), MemberType = typeof(TestEngines))]
    public void A_test_database_takes_a_module_and_is_dropped_when_the_test_ends(string engine)
    {
        TestStateDatabase dropped;
        using (var database = TestStateDatabase.Create(engine))
        {
            dropped = database;
            Assert.Equal(engine, database.EngineId);
            Assert.Equal(0L, database.Tables("%"));
            database.Open([AuditModule.Module]);
            Assert.True(database.Tables("%") > 1, "the audit module and the registry made their tables in the test database");
            Assert.True(Exists(dropped));
        }

        Assert.False(Exists(dropped));
    }

    [Theory]
    [MemberData(nameof(TestEngines.Servers), MemberType = typeof(TestEngines))]
    public void A_server_database_names_its_password_by_reference_and_unsets_it_when_dropped(string engine)
    {
        string variable;
        using (var database = TestStateDatabase.Create(engine))
        {
            variable = database.PasswordVariable;
            Assert.Contains("env:" + variable, database.Connection, StringComparison.Ordinal);
            Assert.False(string.IsNullOrEmpty(System.Environment.GetEnvironmentVariable(variable)));
            Assert.Equal(System.Environment.GetEnvironmentVariable(variable), database.ChildVariables[variable]);
            Assert.Equal(database.Connection, database.ChildVariables[SuiteEnvironment.StateConnectionVariable]);
        }

        Assert.Null(System.Environment.GetEnvironmentVariable(variable));
    }

    [Theory]
    [MemberData(nameof(TestEngines.All), MemberType = typeof(TestEngines))]
    public void The_state_section_is_read_by_the_products_settings_and_opens_the_database(string engine)
    {
        var directory = Directory.CreateTempSubdirectory("dbdatakit-test-state-");
        try
        {
            using var database = TestStateDatabase.CreateFor(directory.FullName, engine);
            var file = Path.Combine(directory.FullName, "server.yaml");
            File.WriteAllText(file, "schemaVersion: 2\n" + database.Yaml);
            var settings = StateSettingsResolver.Resolve(SuiteEnvironment.StateInputs("runner", file, null, "--state-engine", null, "--state-connection", _ => null)).Settings;
            Assert.Equal(database.EngineId, settings.EngineId);
            Assert.Equal(database.Settings.ConnectionString, settings.ConnectionString);
            if (database.IsServer) Assert.DoesNotContain(database.Environment(database.PasswordVariable)!, File.ReadAllText(file), StringComparison.Ordinal);

            StateOpener.Open(settings, Path.Combine(directory.FullName, SqliteTestEngine.FileName), [AuditModule.Module], secrets: new SecretResolverChain([new EnvSecretProvider()]));
            Assert.True(database.Tables("%") > 1, "opening through the settings reached the test database");
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    [Theory]
    [MemberData(nameof(TestEngines.All), MemberType = typeof(TestEngines))]
    public void A_test_reads_and_changes_rows_through_the_library_with_parameters(string engine)
    {
        using var database = TestStateDatabase.Create(engine);
        database.Execute("CREATE TABLE probe (id INT NOT NULL, label VARCHAR(20) NULL)");
        Assert.Equal(1, database.Execute("INSERT INTO probe (id, label) VALUES (@id, @label)", new { id = 7, label = "seven" }));
        Assert.Equal(1, database.Execute("INSERT INTO probe (id, label) VALUES (@id, @label)", new { id = 8, label = (string?)null }));
        Assert.Equal("seven", database.Scalar("SELECT label FROM probe WHERE id = @id", new { id = 7 }));
        Assert.Equal(1L, Convert.ToInt64(database.Scalar("SELECT COUNT(*) FROM probe WHERE label IS NULL")));
        Assert.Equal(1L, database.Tables("probe"));
    }

    [Fact]
    public void Sqlite_needs_no_server_and_its_database_is_a_file_deleted_with_its_folder()
    {
        string folder;
        using (var database = TestStateDatabase.Create(TestEngines.Sqlite))
        {
            Assert.False(database.IsServer);
            folder = database.TemporaryFolder!;
            database.Open([AuditModule.Module]);
            Assert.True(File.Exists(database.File));
            Assert.Equal("sqlite", database.Settings.Engine);
            Assert.Null(database.Settings.ConnectionString);
            Assert.Null(database.Environment(SuiteEnvironment.StateConnectionVariable));
            Assert.Equal("sqlite", database.Environment(SuiteEnvironment.StateEngineVariable));
        }

        Assert.False(Directory.Exists(folder));
    }

    [Fact]
    public void A_folders_database_on_sqlite_is_the_folders_own_file_and_stays_with_it()
    {
        var directory = Directory.CreateTempSubdirectory("dbdatakit-test-state-");
        try
        {
            using (var database = TestStateDatabase.CreateFor(directory.FullName, TestEngines.Sqlite))
            {
                Assert.Equal(Path.Combine(directory.FullName, "state.db"), database.File);
                database.Open([AuditModule.Module]);
            }

            Assert.True(File.Exists(Path.Combine(directory.FullName, "state.db")), "the folder's file belongs to the folder");
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    [Fact]
    public void A_folders_database_is_the_same_until_the_folder_is_released()
    {
        var directory = Directory.CreateTempSubdirectory("dbdatakit-test-state-");
        try
        {
            var first = TestFolderStates.For(directory.FullName);
            var nested = TestFolderStates.For(Path.Combine(directory.FullName, "inner"));
            Assert.Same(first, TestFolderStates.For(directory.FullName + Path.DirectorySeparatorChar));
            first.Open([AuditModule.Module]);

            TestFolderStates.Release(directory.FullName);
            if (first.IsServer) Assert.False(Exists(first));
            if (nested.IsServer) Assert.False(Exists(nested));
            Assert.NotSame(first, TestFolderStates.For(directory.FullName));
        }
        finally
        {
            TestFolderStates.Release(directory.FullName);
            directory.Delete(recursive: true);
        }
    }

    [Fact]
    public void A_folders_environment_reader_skips_the_test_at_once_when_the_runs_engine_is_not_available()
    {
        var directory = Directory.CreateTempSubdirectory("dbdatakit-test-state-");
        try
        {
            // a command running in the background would otherwise meet the skip inside the reader, and stop;
            // caught by hand: Record.Exception lets a skip through, which would skip this test as well
            Exception? thrown = null;
            try
            {
                TestFolderStates.Environment(directory.FullName);
            }
            catch (Exception e)
            {
                thrown = e;
            }

            if (TestEngines.RunEngine.Unavailable() is { } why && !TestEngines.RunEngine.Required)
            {
                Assert.IsType<Xunit.Sdk.SkipException>(thrown);
                Assert.Contains(why, thrown.Message, StringComparison.Ordinal);
            }
            else
            {
                Assert.Null(thrown);
                Assert.Equal(TestEngines.RunEngine.Setting, TestFolderStates.Environment(directory.FullName)(SuiteEnvironment.StateEngineVariable));
            }
        }
        finally
        {
            TestFolderStates.Release(directory.FullName);
            directory.Delete(recursive: true);
        }
    }

    [Fact]
    public void The_engines_are_named_the_way_settings_and_the_state_layer_name_them()
    {
        Assert.Equal(StateEngineIds.Postgres, TestEngines.For("postgres").Id);
        Assert.Equal(StateEngineIds.Postgres, TestEngines.For("PostgreSQL").Id);
        Assert.Equal(StateEngineIds.MsSql, TestEngines.For(StateEngineIds.MsSql).Id);
        Assert.Equal("mssql", TestEngines.For("sqlserver").Name);
        Assert.Equal("sqlite", TestEngines.For(StateEngineIds.Sqlite).Setting);
        Assert.Equal(StateEngineIds.Postgres, TestEngines.For("postgres16").Id);
        Assert.True(TestEngines.For(TestEngines.AnyServer).IsServer);
        var refused = Assert.Throws<ArgumentException>(() => TestEngines.For("oracle"));
        Assert.Contains("postgres, mssql, sqlite", refused.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void The_run_takes_postgres_unless_the_run_variable_names_another_engine()
    {
        var named = System.Environment.GetEnvironmentVariable(TestEngines.RunVariable);
        Assert.Equal(string.IsNullOrWhiteSpace(named) ? StateEngineIds.Postgres : TestEngines.For(named).Id, TestEngines.Run);
    }

    private static bool Exists(TestStateDatabase database)
    {
        if (!database.IsServer) return File.Exists(database.File) || Directory.Exists(database.TemporaryFolder);
        using var other = TestStateDatabase.Create(database.EngineId);
        return Convert.ToInt64(other.Scalar(other.EngineId == StateEngineIds.MsSql
            ? "SELECT COUNT(*) FROM sys.databases WHERE name = @name"
            : "SELECT COUNT(*) FROM pg_database WHERE datname = @name", new { name = database.Name })) == 1;
    }
}
