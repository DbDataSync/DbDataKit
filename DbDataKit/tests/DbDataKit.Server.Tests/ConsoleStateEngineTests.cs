using DbDataKit.Server;
using DbDataKit.State;
using EngineNames = DbDataKit.Dialect.EngineNames;

namespace DbDataKit.Server.Tests;

/// <summary>The console keeps its state on the SQL Server or PostgreSQL database its operator names (plan 13a, P11), with the password a secret reference; SQLite, or nothing named, is refused naming the setting.</summary>
public sealed class ConsoleStateEngineTests : IDisposable
{
    private readonly string directory = Directory.CreateTempSubdirectory("ddk-console-state").FullName;

    public void Dispose() => TestFolders.Delete(directory);

    [Fact]
    public void A_state_database_from_before_the_modules_is_refused_naming_the_database_and_is_left_as_it_was()
    {
        using var database = TestStateDatabase.CreateFor(directory);
        // what an earlier console wrote: one schema version for the whole database
        var old = database.Open(new StateSchema([IdentitySchema.Accounts, IdentitySchema.Invites, NotificationSchema.Feed, IdentitySchema.AccountKeys]));
        using (var connection = old.OpenConnection())
        using (var insert = connection.CreateCommand())
        {
            insert.CommandText = "INSERT INTO Users (Id, DisplayName, Role, Enabled, CreatedAtUtc) VALUES ('pat', 'Pat', 'Admin', 1, '2026-01-01T00:00:00Z');";
            insert.ExecuteNonQuery();
        }

        var refused = Assert.Throws<InvalidOperationException>(() => ConsoleState.Open(directory, database.ResolvedSettings));

        Assert.Contains(database.Name, refused.Message);
        Assert.Contains("one schema version", refused.Message);
        using var check = old.OpenConnection();      // refused, not converted and not damaged
        using var count = check.CreateCommand();
        count.CommandText = "SELECT COUNT(*) FROM Users;";
        Assert.Equal(1L, Convert.ToInt64(count.ExecuteScalar()));
    }

    [Fact]
    public void Nothing_named_is_refused_naming_the_settings_and_the_flags_win_over_the_environment()
    {
        Assert.Null(ConsoleState.SettingsFrom(_ => null));

        var fromEnvironment = ConsoleState.SettingsFrom(name => name == ConsoleState.EngineVariable ? EngineNames.SqlServer : name == ConsoleState.ConnectionVariable ? "Server=a" : null);
        Assert.Equal(EngineNames.SqlServer, fromEnvironment!.Engine);

        var flagged = ConsoleState.SettingsFrom(name => name == ConsoleState.EngineVariable ? EngineNames.SqlServer : null, EngineNames.Postgres, "Host=b");
        Assert.Equal((EngineNames.Postgres, "Host=b"), (flagged!.Engine, flagged.ConnectionString));

        var refused = Assert.Throws<ServiceStateEngineException>(() => ConsoleState.Open(directory, environment: _ => null));
        Assert.Contains("No state engine is named for the console", refused.Message);
        Assert.Contains(ConsoleState.SettingsFileIn(directory), refused.Message);
        Assert.Contains("DBDATAKIT_STATE_SERVER_ENGINE", refused.Message);
        Assert.False(File.Exists(Path.Combine(directory, "state.db")));
    }

    [Fact]
    public void A_state_that_names_sqlite_is_refused_naming_where_it_was_named()
    {
        var refused = Assert.Throws<ServiceStateEngineException>(() => ConsoleState.Open(directory, environment: name => name == "DBDATAKIT_STATE_ENGINE" ? EngineNames.Sqlite : null));
        Assert.Contains("The state engine of the console is 'sqlite' (named by environment variable DBDATAKIT_STATE_ENGINE)", refused.Message);
        Assert.Contains("SQLite is no longer a service's state engine", refused.Message);
        Assert.False(File.Exists(Path.Combine(directory, "state.db")));
    }

    [Fact]
    public void A_server_engine_without_a_connection_string_stops_the_open_and_says_why() =>
        Assert.Contains("needs a connection string", Assert.Throws<InvalidOperationException>(() => ConsoleState.Open(directory, new StateSettings(EngineNames.Postgres))).Message);

    [Fact]
    public void Users_are_kept_in_a_postgresql_database_the_operator_names_with_the_password_from_the_environment()
    {
        using var database = TestStateDatabase.CreateFor(directory);
        var opened = ConsoleState.Open(directory, database.Settings, database.Environment);

        var users = new IdentityUserStore(opened);
        var made = users.CreateUser("Pat", null);
        Assert.Equal(made.Id, users.List().Single().Id);
        Assert.False(File.Exists(Path.Combine(directory, "state.db")));
    }
}
