using DbDataKit.Secrets;
using DbDataKit.State;

namespace DbDataKit.Testing.State.Tests;

public sealed class TestStateDatabaseTests
{
    public static TheoryData<string> Engines => [StateEngineIds.Postgres, StateEngineIds.MsSql];

    [Theory]
    [MemberData(nameof(Engines))]
    public void A_test_database_takes_a_module_and_is_dropped_when_the_test_ends(string engine)
    {
        using var other = TestStateDatabase.Create(engine);
        string name;
        using (var database = TestStateDatabase.Create(engine))
        {
            name = database.Name;
            Assert.Equal(1L, Exists(other, name));
            Assert.Equal(0L, database.Tables("%"));
            database.Open([AuditModule.Module]);
            Assert.True(database.Tables("%") > 1, "the audit module and the registry made their tables in the test database");
            Assert.Contains("env:" + database.PasswordVariable, database.Connection, StringComparison.Ordinal);
        }

        Assert.Equal(0L, Exists(other, name));
    }

    [Theory]
    [MemberData(nameof(Engines))]
    public void The_state_section_is_read_by_the_products_settings_and_opens_the_database_through_its_password_reference(string engine)
    {
        using var database = TestStateDatabase.Create(engine);
        var directory = Directory.CreateTempSubdirectory("dbdatakit-test-state-");
        try
        {
            var file = Path.Combine(directory.FullName, "server.yaml");
            File.WriteAllText(file, "schemaVersion: 2\n" + database.Yaml);
            var settings = StateSettingsResolver.Resolve(SuiteEnvironment.StateInputs("runner", file, null, "--state-engine", null, "--state-connection", _ => null)).Settings;
            Assert.Equal(database.EngineId, settings.EngineId);
            Assert.Equal(database.Connection, settings.ConnectionString);
            Assert.DoesNotContain(database.Environment(database.PasswordVariable)!, File.ReadAllText(file), StringComparison.Ordinal);

            StateOpener.Open(settings, Path.Combine(directory.FullName, "unused.db"), [AuditModule.Module], secrets: new SecretResolverChain([new EnvSecretProvider()]));
            Assert.True(database.Tables("%") > 1, "opening through the settings reached the test database");
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    [Fact]
    public void An_engine_with_no_test_server_is_refused_naming_the_engines_there_are()
    {
        var refused = Assert.Throws<ArgumentException>(() => TestStateDatabase.Create("sqlite"));
        Assert.Contains("postgres or mssql", refused.Message, StringComparison.Ordinal);
    }

    private static long Exists(TestStateDatabase on, string name) => Convert.ToInt64(on.Scalar(on.EngineId == StateEngineIds.MsSql
        ? $"SELECT COUNT(*) FROM sys.databases WHERE name = '{name}'"
        : $"SELECT COUNT(*) FROM pg_database WHERE datname = '{name}'"));
}
