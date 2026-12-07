using DbDataKit.Server;
using DbDataKit.State;

namespace DbDataKit.Server.Tests;

/// <summary>The console keeps its state on the engine its operator names (plan 13a, P11): SQLite unless flags or the environment say otherwise, and a PostgreSQL database when one is named, with the password a secret reference.</summary>
public sealed class ConsoleStateEngineTests : IDisposable
{
    private readonly string directory = Directory.CreateTempSubdirectory("ddk-console-state").FullName;

    public void Dispose() => TestFolders.Delete(directory);

    [Fact]
    public void A_state_database_from_before_the_modules_is_refused_naming_the_database_and_is_left_as_it_was()
    {
        // the console's own database: on SQLite the file in its directory, which the console opens there
        using var database = TestStateDatabase.CreateFor(directory);
        // what an earlier console wrote: one schema version for the whole database
        var old = database.Open(new StateSchema([IdentitySchema.Accounts, IdentitySchema.Invites, NotificationSchema.Feed, IdentitySchema.AccountKeys]));
        new UserStore(old).CreateUser("Pat", null, UserRole.Admin);

        var refused = Assert.Throws<InvalidOperationException>(() => ConsoleState.Open(directory, database.ResolvedSettings));

        Assert.Contains(database.IsServer ? database.Name : "state.db", refused.Message);
        Assert.Contains("one schema version", refused.Message);
        Assert.Single(new UserStore(old).List());   // refused, not converted and not damaged
    }

    [Fact]
    public void Nothing_named_is_sqlite_in_the_console_directory_and_the_flags_win_over_the_environment()
    {
        Assert.Null(ConsoleState.SettingsFrom(_ => null));

        var fromEnvironment = ConsoleState.SettingsFrom(name => name == ConsoleState.EngineVariable ? "mssql" : name == ConsoleState.ConnectionVariable ? "Server=a" : null);
        Assert.Equal("mssql", fromEnvironment!.Engine);

        var flagged = ConsoleState.SettingsFrom(name => name == ConsoleState.EngineVariable ? "mssql" : null, "postgres", "Host=b");
        Assert.Equal(("postgres", "Host=b"), (flagged!.Engine, flagged.ConnectionString));

        var database = ConsoleState.Open(directory);
        Assert.Equal(StateEngineIds.Sqlite, database.Dialect.Engine);
        Assert.True(File.Exists(Path.Combine(directory, "state.db")));
    }

    [Fact]
    public void A_server_engine_without_a_connection_string_stops_the_open_and_says_why() =>
        Assert.Contains("needs a connection string", Assert.Throws<InvalidOperationException>(() => ConsoleState.Open(directory, new StateSettings("postgres"))).Message);

    [Fact]
    public void Users_are_kept_in_a_postgresql_database_the_operator_names_with_the_password_from_the_environment()
    {
        using var database = TestStateDatabase.CreateFor(directory);
        var opened = ConsoleState.Open(directory, database.Settings, database.Environment);

        var users = new IdentityUserStore(opened);
        var made = users.CreateUser("Pat", null, UserRole.Admin);
        Assert.Equal(made.Id, users.List().Single().Id);
        // a server engine keeps no SQLite file; on SQLite the users are in the console directory's own file
        Assert.Equal(!database.IsServer, File.Exists(Path.Combine(directory, "state.db")));
    }
}
