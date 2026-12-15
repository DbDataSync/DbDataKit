using DbDataKit.Secrets;
using DbDataKit.State;
using EngineNames = DbDataKit.Dialect.EngineNames;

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
            Assert.Equal(EngineNames.Sqlite, database.Settings.Engine);
            Assert.Null(database.Settings.ConnectionString);
            Assert.Null(database.Environment(SuiteEnvironment.StateConnectionVariable));
            Assert.Equal(EngineNames.Sqlite, database.Environment(SuiteEnvironment.StateEngineVariable));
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
                var unavailable = Assert.IsType<TestStateEngineUnavailableException>(thrown);
                Assert.StartsWith(TestStateEngineUnavailableException.SkipToken, unavailable.Message, StringComparison.Ordinal);   // xunit v3 skips the test
                Assert.Contains(why, unavailable.Message, StringComparison.Ordinal);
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
        Assert.Equal(StateEngineIds.Postgres, TestEngines.For(EngineNames.Postgres).Id);
        Assert.Equal(StateEngineIds.Postgres, TestEngines.For("PostgreSQL").Id);
        Assert.Equal(StateEngineIds.SqlServer, TestEngines.For(StateEngineIds.SqlServer).Id);
        Assert.Equal(EngineNames.SqlServer, TestEngines.For("mssql").Name);
        Assert.Equal(EngineNames.Sqlite, TestEngines.For(StateEngineIds.Sqlite).Setting);
        Assert.Equal(StateEngineIds.Postgres, TestEngines.For("postgres16").Id);
        Assert.True(TestEngines.For(TestEngines.AnyServer).IsServer);
        var refused = Assert.Throws<ArgumentException>(() => TestEngines.For(EngineNames.Oracle));
        Assert.Contains("postgres, sqlserver, sqlite", refused.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void The_run_takes_postgres_unless_the_run_variable_names_another_engine()
    {
        var named = System.Environment.GetEnvironmentVariable(TestEngines.RunVariable);
        Assert.Equal(string.IsNullOrWhiteSpace(named) ? StateEngineIds.Postgres : TestEngines.For(named).Id, TestEngines.Run);
    }

    [Theory]
    [MemberData(nameof(TestEngines.Servers), MemberType = typeof(TestEngines))]
    public void A_server_databases_login_and_connection_parts_reach_it_without_a_providers_builder(string engine)
    {
        using var database = TestStateDatabase.Create(engine);
        var login = database.Login;
        Assert.Equal(database.Name, login.Database);
        Assert.Equal(System.Environment.GetEnvironmentVariable(database.PasswordVariable), login.Password);
        Assert.False(string.IsNullOrEmpty(login.User));
        Assert.False(string.IsNullOrEmpty(login.Host));

        // the same database, as another product would write its connection with a reference for the password
        Assert.Contains("env:OTHER_VARIABLE", database.ConnectionWith(password: "env:OTHER_VARIABLE"), StringComparison.Ordinal);
        Assert.Contains("master_or_postgres", database.ConnectionWith(database: "master_or_postgres"), StringComparison.Ordinal);
    }

    [Theory]
    [MemberData(nameof(TestEngines.Servers), MemberType = typeof(TestEngines))]
    public void A_connection_string_made_from_the_database_s_own_opens_on_its_engine(string engine)
    {
        using var database = TestStateDatabase.Create(engine);
        // a setting both providers read, added the way a test adds one to the string it hands on
        using var connection = database.OpenConnection(database.RealConnection + ";Application Name=dbdatakit-test");
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT 1";
        Assert.Equal(1L, Convert.ToInt64(command.ExecuteScalar()));
    }

    [Theory]
    [MemberData(nameof(TestEngines.Servers), MemberType = typeof(TestEngines))]
    public void A_login_made_on_a_test_database_connects_to_it_and_is_dropped_with_it(string engine)
    {
        string login;
        using (var database = TestStateDatabase.Create(engine))
        {
            login = database.CreateLogin("Lo9in_Test_Pw!");
            using var connection = database.OpenConnection(login, "Lo9in_Test_Pw!");
            using var command = connection.CreateCommand();
            command.CommandText = "SELECT 1";
            Assert.Equal(1L, Convert.ToInt64(command.ExecuteScalar()));
        }

        using var other = TestStateDatabase.Create(engine);
        Assert.Equal(0L, Convert.ToInt64(other.Scalar(other.EngineId == StateEngineIds.SqlServer
            ? "SELECT COUNT(*) FROM sys.server_principals WHERE name = @login"
            : "SELECT COUNT(*) FROM pg_roles WHERE rolname = @login", new { login })));
    }

    [Fact]
    public void Sqlite_has_no_login_and_says_which_engine_to_ask_for()
    {
        using var database = TestStateDatabase.Create(TestEngines.Sqlite);
        Assert.Contains(TestEngines.AnyServer, Assert.Throws<InvalidOperationException>(() => database.Login).Message, StringComparison.Ordinal);
        Assert.Throws<InvalidOperationException>(() => database.CreateLogin("x"));
    }

    [Fact]
    public void An_engine_that_is_not_up_is_null_to_TryCreate_and_its_Create_says_why_with_the_skip_token()
    {
        var engine = TestEngines.For("postgres16");
        if (engine.Unavailable() is null || engine.Required) Assert.Skip("PostgreSQL 16 is up here, or required: this test needs an engine that is not");

        Assert.Null(TestStateDatabase.TryCreate("postgres16"));
        // caught by hand: Record.Exception lets a skip through, which would skip this test as well
        Exception? thrown = null;
        try
        {
            TestStateDatabase.Create("postgres16");
        }
        catch (Exception e)
        {
            thrown = e;
        }

        var unavailable = Assert.IsType<TestStateEngineUnavailableException>(thrown);
        Assert.StartsWith(TestStateEngineUnavailableException.SkipToken, unavailable.Message, StringComparison.Ordinal);
        Assert.Contains("DBDATAKIT_TEST_POSTGRES16", unavailable.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Every_file_under_a_folder_is_read_back_with_gzip_files_opened_and_the_secret_store_left_out()
    {
        var folder = Directory.CreateTempSubdirectory("dbdatakit-test-files-");
        try
        {
            File.WriteAllText(Path.Combine(folder.FullName, "settings.yaml"), "plain text");
            using (var gzip = new System.IO.Compression.GZipStream(File.Create(Path.Combine(folder.FullName, "table.gz")), System.IO.Compression.CompressionMode.Compress))
                gzip.Write("packed row"u8);
            Directory.CreateDirectory(Path.Combine(folder.FullName, "secrets"));
            File.WriteAllText(Path.Combine(folder.FullName, "secrets", "store"), "the password");

            var text = TestFiles.EverythingUnder(folder.FullName, Path.Combine(folder.FullName, "missing"));
            Assert.Contains("plain text", text, StringComparison.Ordinal);
            Assert.Contains("packed row", text, StringComparison.Ordinal);
            Assert.DoesNotContain("the password", text, StringComparison.Ordinal);
        }
        finally
        {
            folder.Delete(recursive: true);
        }
    }

    private static bool Exists(TestStateDatabase database)
    {
        if (!database.IsServer) return File.Exists(database.File) || Directory.Exists(database.TemporaryFolder);
        using var other = TestStateDatabase.Create(database.EngineId);
        return Convert.ToInt64(other.Scalar(other.EngineId == StateEngineIds.SqlServer
            ? "SELECT COUNT(*) FROM sys.databases WHERE name = @name"
            : "SELECT COUNT(*) FROM pg_database WHERE datname = @name", new { name = database.Name })) == 1;
    }
}
