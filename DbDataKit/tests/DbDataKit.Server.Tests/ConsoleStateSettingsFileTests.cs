using DbDataKit.Server;
using DbDataKit.Cli;
using DbDataKit.State;
using EngineNames = DbDataKit.Dialect.EngineNames;

namespace DbDataKit.Server.Tests;

/// <summary>Plan 29b C07: the console reads the <c>state:</c> section of <c>settings.yaml</c> in its directory, with the flag first, then the environment, then the file; nothing named is refused.</summary>
[Trait("Category", "WindowsSensitive")]   // the settings file written and read, with Windows paths in it
public sealed class ConsoleStateSettingsFileTests : IDisposable
{
    private readonly string directory = Directory.CreateTempSubdirectory("ddk-console-c07").FullName;

    public void Dispose()
    {
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        TestFolders.Delete(directory);
    }

    private string SettingsFile => Path.Combine(directory, "settings.yaml");

    private void Write(string engine, string connection) => new StateSettingsWriter().Write(SettingsFile, new StateSettings(engine, connection));

    private async Task<(int Exit, string Out, string Err, IDictionary<string, object?> Data)> Run(Func<string, string?> environment, params string[] args)
    {
        var o = new StringWriter();
        var e = new StringWriter();
        var context = new CliContext(o, e, TextReader.Null);
        var exit = await ConsoleCli.Router(environment).RunAsync([.. args, "--repo", directory], context);
        return (exit, o.ToString(), e.ToString(), context.Data);
    }

    /// <summary>Opens the state the way the console does and writes one record and reads it back.</summary>
    private static void WriteAndRead(StateDatabase database)
    {
        var users = new IdentityUserStore(database);
        var made = users.CreateUser("Pat", null, UserRole.Admin);
        Assert.Equal(made.Id, users.List().Single().Id);
    }

    [Fact]
    public async Task Nothing_named_stops_the_start_naming_the_setting_and_no_file_is_created()
    {
        var resolved = ConsoleState.Resolve(directory, _ => null);
        Assert.Equal(StateSources.Defaults, resolved.Sources);

        var run = await Run(_ => null, "server", "run", "--listen", "https://localhost:0");

        Assert.Equal(DbDataKit.State.Cli.StateExit.Settings, run.Exit);
        Assert.Contains("No state engine is named for the console", run.Err);
        Assert.Contains(SettingsFile, run.Err);
        Assert.False(File.Exists(Path.Combine(directory, "state.db")));
        Assert.False(File.Exists(SettingsFile));
    }

    [Fact]
    public async Task A_settings_file_that_names_sqlite_stops_the_start_naming_the_file()
    {
        new StateSettingsWriter().Write(SettingsFile, new StateSettings(EngineNames.Sqlite));

        var run = await Run(_ => null, "server", "run", "--listen", "https://localhost:0");

        Assert.Equal(DbDataKit.State.Cli.StateExit.Settings, run.Exit);
        Assert.Contains($"The state engine of the console is 'sqlite' (named by file {SettingsFile})", run.Err);
        Assert.False(File.Exists(Path.Combine(directory, "state.db")));
    }

    [Theory]
    [InlineData(EngineNames.Postgres)]
    [InlineData(EngineNames.SqlServer)]
    public void A_state_section_with_a_secret_reference_starts_the_console_on_that_engine(string engine)
    {
        using var db = TestStateDatabase.Create(engine);
        Write(engine, db.Connection);

        var resolved = ConsoleState.Resolve(directory, db.PasswordOnly);

        Assert.Equal(StateSourceKind.File, resolved.Sources.Engine.Kind);
        Assert.Equal(SettingsFile, resolved.Sources.Engine.Name);
        var database = ConsoleState.Open(directory, resolved.Settings, db.PasswordOnly);
        {
            Assert.Equal(engine == EngineNames.SqlServer ? StateEngineIds.SqlServer : StateEngineIds.Postgres, database.Dialect.Engine);
            WriteAndRead(database);
        }

        Assert.False(File.Exists(Path.Combine(directory, "state.db")), "a server engine keeps no SQLite file");
        Assert.True(db.Tables("%") > 0);
    }

    [Theory]
    [InlineData(EngineNames.Postgres)]
    [InlineData(EngineNames.SqlServer)]
    public async Task The_environment_beats_the_file_and_the_flag_beats_the_environment_and_state_show_names_each(string engine)
    {
        using var databases = new TestStateDatabases();
        var (inFile, inEnvironment, onFlag) = (databases.Add("file", engine), databases.Add("environment", engine), databases.Add("flag", engine));
        string? Passwords(string name) => inFile.PasswordOnly(name) ?? inEnvironment.PasswordOnly(name) ?? onFlag.PasswordOnly(name);
        Write(engine, inFile.Connection);

        // the file alone
        var fromFile = await Run(Passwords, "state", "show", "--offline");
        Assert.Equal(0, fromFile.Exit);
        Assert.Contains($"engine       {(engine == EngineNames.SqlServer ? StateEngineIds.SqlServer : StateEngineIds.Postgres)}", fromFile.Out);
        Assert.Contains($"file {SettingsFile}", fromFile.Out);

        // the environment beats the file: another database, from the variable
        string? Env(string name) => name == ConsoleState.ConnectionVariable ? inEnvironment.Connection : Passwords(name);
        var resolved = ConsoleState.Resolve(directory, Env);
        Assert.Equal(inEnvironment.Connection, resolved.Settings.ConnectionString);
        Assert.Equal(new StateSource(StateSourceKind.Environment, ConsoleState.ConnectionVariable), resolved.Sources.Connection);
        Assert.Equal(StateSourceKind.File, resolved.Sources.Engine.Kind);
        WriteAndRead(ConsoleState.Open(directory, resolved.Settings, Env));
        Assert.True(inEnvironment.Tables("%") > 0, "the environment's database holds the state");
        var fromEnvironment = await Run(Env, "state", "show", "--offline");
        Assert.Contains($"environment variable {ConsoleState.ConnectionVariable}", fromEnvironment.Out);
        var json = (IDictionary<string, object?>)((IDictionary<string, object?>)fromEnvironment.Data["sources"]!)["connection"]!;
        Assert.Equal(("environment", ConsoleState.ConnectionVariable), (json["kind"], json["name"]));

        // the flag beats the environment: a third database, the engine still the file's
        var flagged = ConsoleState.Resolve(directory, Env, null, onFlag.Connection, "--state-engine", "--state-connection");
        Assert.Equal(onFlag.Connection, flagged.Settings.ConnectionString);
        Assert.Equal(new StateSource(StateSourceKind.Flag, "--state-connection"), flagged.Sources.Connection);
        Assert.Equal(StateSourceKind.File, flagged.Sources.Engine.Kind);
        WriteAndRead(ConsoleState.Open(directory, flagged.Settings, Env));
        Assert.True(onFlag.Tables("%") > 0, "the flag's database holds the state");
        Assert.Equal(0L, inFile.Tables("%"));
        var fromFlag = await Run(Env, "state", "show", "--offline", "--engine", engine);
        Assert.Contains("flag --engine", fromFlag.Out);
    }

    [Fact]
    public async Task A_typo_in_the_state_section_is_refused_with_a_suggestion_naming_the_file()
    {
        File.WriteAllText(SettingsFile, "state:\n  engin: postgres\n");

        var refused = Assert.Throws<InvalidOperationException>(() => ConsoleState.Resolve(directory, _ => null));
        Assert.Contains(SettingsFile, refused.Message);
        Assert.Contains("did you mean 'engine'", refused.Message);

        var shown = await Run(_ => null, "state", "show");
        Assert.Equal(10, shown.Exit);
        Assert.Contains(SettingsFile, shown.Err);
    }

    [Theory]
    [InlineData(EngineNames.Postgres)]
    [InlineData(EngineNames.SqlServer)]
    public async Task State_init_for_a_group_writes_the_consoles_own_file_and_the_console_then_uses_it(string engine)
    {
        using var db = TestStateDatabase.Create(engine);

        var init = await Run(db.PasswordOnly, "state", "init", "--topology", "group", "--engine", engine, "--connection", db.Connection, "--admin-connection", db.Connection, "--apply");

        Assert.True(init.Exit == 0, init.Out + init.Err);
        Assert.True(File.Exists(SettingsFile), "init writes settings.yaml in the console directory with no --settings");
        var resolved = ConsoleState.Resolve(directory, db.PasswordOnly);
        Assert.Equal(StateSourceKind.File, resolved.Sources.Engine.Kind);
        Assert.False(resolved.Settings.IsSqlite);
        var database = ConsoleState.Open(directory, resolved.Settings, db.PasswordOnly);
        WriteAndRead(database);
        Assert.False(File.Exists(Path.Combine(directory, "state.db")));
    }

    [Fact]
    public async Task State_init_for_a_service_needs_a_server_engine()
    {
        var init = await Run(_ => null, "state", "init", "--topology", "service");

        Assert.Equal(CliExit.Usage, init.Exit);
        Assert.Contains("--topology service needs --engine sqlserver or --engine postgres", init.Out + init.Err);
        Assert.False(File.Exists(SettingsFile));
    }
}
