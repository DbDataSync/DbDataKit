using System.Data.Common;
using System.Text.Json.Nodes;
using DbDataKit.Cli;
using DbDataKit.Secrets;
using DbDataKit.Testing.State;

namespace DbDataKit.State.Cli.Tests;

/// <summary>What one run of a verb printed.</summary>
public sealed record Ran(int Exit, string Out, string Error, JsonNode Json)
{
    public string All => Out + Error + Json.ToJsonString();

    public JsonNode Data => Json["data"]!;
}

/// <summary>
/// A test database per test (<see cref="TestStateDatabase"/>) on SQLite, SQL Server or PostgreSQL, with the helpers to run the <c>state</c> verbs
/// against it as a product would register them. A SQLite database is a file in a folder that does not exist yet, as a product's is before its
/// first start.
/// </summary>
public sealed class StateCliHarness : IDisposable
{
    public const string Password = "Pl@nted_Secret_Pw9";

    private readonly List<TestStateDatabase> _databases = [];
    private readonly DirectoryInfo _folder = Directory.CreateTempSubdirectory("dbdatakit-statecli-");

    public static TheoryData<string> Engines => [.. TestEngines.AllIds];

    public static TheoryData<string> ServerEngines => [.. TestEngines.ServerIds];

    public static StateModule Module(string name, int migrations = 2) => new(name, StateScopeKind.Install,
        [.. new[] { "CREATE TABLE {table:item} (id {{key}} PRIMARY KEY, label {{text}} NULL);", "CREATE TABLE {table:extra} (id {{key}} PRIMARY KEY);" }.Take(migrations)]);

    /// <summary>A new database on <paramref name="engine"/>; on SQLite its file is in a folder not made yet.</summary>
    public TestStateDatabase Provision(string engine)
    {
        var database = TestStateDatabase.CreateFor(Path.Combine(_folder.FullName, Guid.NewGuid().ToString("N")[..8], "not-yet"), engine);
        _databases.Add(database);
        return database;
    }

    /// <summary>The state over <paramref name="db"/> with <paramref name="modules"/> in the install's scope.</summary>
    public static StateDatabase Open(TestStateDatabase db, IEnumerable<StateModule> modules, StateNamespaceSettings? settings = null) =>
        db.Open(modules, StateScope.Install, settings);

    /// <summary>Grants <paramref name="login"/> the rights of <paramref name="level"/> on <paramref name="modules"/>.</summary>
    public static void Grant(TestStateDatabase db, IEnumerable<StateModule> modules, string login, GrantLevel level)
    {
        foreach (var statement in StateGrants.Statements(StateLayout.Create(db.EngineId, modules, StateScope.Install), login, level)) db.Execute(statement);
    }

    /// <summary>The database as another login, for a test of what the login may read.</summary>
    public sealed record As(TestStateDatabase Database, string Login)
    {
        public object? Scalar(string sql)
        {
            using var connection = Database.OpenConnection(Login, Password);
            using var command = connection.CreateCommand();
            command.CommandText = sql;
            return command.ExecuteScalar();
        }
    }

    /// <summary>The engine name settings use.</summary>
    public static string EngineName(string engine) => TestEngines.For(engine).Setting;

    /// <summary>A product's context over a test database: its settings name the engine and <paramref name="connection"/> (the database's own unless another is given).</summary>
    public static StateVerbContext Context(TestStateDatabase db, IReadOnlyList<StateModule>? modules, string? connection = null, StateNamespaceSettings? namespaces = null, Func<ISecretResolver?>? secrets = null, Func<DbConnection?, string?>? version = null) =>
        new("tool", "the test tool",
            _ => new StateTarget(new StateSettings(db.Engine, db.IsServer ? connection ?? db.RealConnection : null) { Namespaces = namespaces ?? StateNamespaceSettings.Defaults }, db.IsServer ? Path.Combine(Path.GetTempPath(), "unused.db") : db.File!, secrets),
            modules, StateScope.Install, ["repo"], "[--repo <directory>]")
        { EngineVersion = version };

    /// <summary>Runs <c>state &lt;verb&gt;</c> with <c>--format json</c>, as the shared router does.</summary>
    public static async Task<Ran> RunAsync(StateVerbContext context, params string[] args)
    {
        var router = new NounRouter("tool", [StateVerbs.Create(context)], "1.0");
        var output = new StringWriter();
        var error = new StringWriter();
        var text = new StringWriter();
        var textError = new StringWriter();
        var exit = await router.RunAsync(["state", .. args], new CliContext(text, textError, TextReader.Null));
        _ = await router.RunAsync(["state", .. args, "--format", "json"], new CliContext(output, error, TextReader.Null));
        return new Ran(exit, text.ToString(), textError.ToString(), JsonNode.Parse(output.ToString())!);
    }

    public void Dispose()
    {
        foreach (var database in _databases) database.Dispose();
        _folder.Delete(recursive: true);
    }
}
