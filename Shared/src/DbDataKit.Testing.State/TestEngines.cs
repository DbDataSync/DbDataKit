using DbDataKit.State;
using Xunit;

namespace DbDataKit.Testing.State;

/// <summary>
/// The state engines tests run on, and the one a whole run uses. A test names an engine only when it is about the engine: a theory over
/// <see cref="All"/> or <see cref="Servers"/>, <see cref="Sqlite"/> for a local, single-process use, <see cref="AnyServer"/> for behaviour a
/// file cannot have. Every other test takes the run's engine, <see cref="RunVariable"/> (<c>postgres</c> when it is not set).
/// </summary>
public static class TestEngines
{
    /// <summary>The engine of the whole run: <c>postgres</c> (the default), <c>mssql</c> or <c>sqlite</c>.</summary>
    public const string RunVariable = "DBDATAKIT_TEST_STATE_ENGINE";

    /// <summary>Set to <c>true</c>, as CI sets it, a run whose engine is unavailable fails instead of skipping its tests.</summary>
    public const string RequireVariable = "DBDATAKIT_TEST_REQUIRE_STATE_ENGINE";

    public const string Postgres = StateEngineIds.Postgres;

    public const string MsSql = StateEngineIds.MsSql;

    public const string Sqlite = StateEngineIds.Sqlite;

    /// <summary>The run's engine when it is a server; otherwise a server that is available here, PostgreSQL first.</summary>
    public const string AnyServer = "any-server";

    private static readonly ITestStateEngine[] Known =
    [
        new PostgresTestEngine("postgres", "DBDATAKIT_TEST_POSTGRES", "DBDATAKIT_TEST_REQUIRE_POSTGRES", "postgres"),
        new MsSqlTestEngine("mssql", "DBDATAKIT_TEST_SQLSERVER", "DBDATAKIT_TEST_REQUIRE_SQLSERVER", "mssql"),
        new SqliteTestEngine(),
        new MsSqlTestEngine("mssql2022", "DBDATAKIT_TEST_SQLSERVER2022", "DBDATAKIT_TEST_REQUIRE_SQLSERVER2022", "mssql2022"),
        new PostgresTestEngine("postgres16", "DBDATAKIT_TEST_POSTGRES16", "DBDATAKIT_TEST_REQUIRE_POSTGRES16", "postgres16"),
    ];

    /// <summary>The ids of the three engines (<see cref="All"/>).</summary>
    public static IReadOnlyList<string> AllIds { get; } = [Postgres, MsSql, Sqlite];

    /// <summary>The ids of the server engines (<see cref="Servers"/>).</summary>
    public static IReadOnlyList<string> ServerIds { get; } = [Postgres, MsSql];

    /// <summary>The names of the older servers (<see cref="OlderServers"/>).</summary>
    public static IReadOnlyList<string> OlderServerNames { get; } = ["mssql2022", "postgres16"];

    /// <summary>
    /// The three engines, for a theory about the engines (the state library's own tests, migrations, conformance), named as
    /// <c>[MemberData(nameof(TestEngines.All), MemberType = typeof(TestEngines))]</c>. A test class's own property builds its theory data from
    /// <see cref="AllIds"/> (<c>[.. TestEngines.AllIds]</c>) rather than returning this one.
    /// </summary>
    public static TheoryData<string> All => [.. AllIds];

    /// <summary>The server engines, for a theory about what a server does and a file cannot (a group of instances, a second login).</summary>
    public static TheoryData<string> Servers => [.. ServerIds];

    /// <summary>
    /// The server engines as a settings file and a command line name them (<c>postgres</c>, <c>mssql</c>), for a theory whose test writes the
    /// engine into a product's settings or passes it to a command (<c>state move --to-engine</c>).
    /// </summary>
    public static TheoryData<string> ServerNames => ["postgres", "mssql"];

    /// <summary>The previous release of each server engine, which the state layer still supports: SQL Server 2022 and PostgreSQL 16.</summary>
    public static TheoryData<string> OlderServers => [.. OlderServerNames];

    /// <summary>The run's engine (<see cref="RunVariable"/>).</summary>
    public static ITestStateEngine RunEngine
    {
        get
        {
            var named = System.Environment.GetEnvironmentVariable(RunVariable);
            return string.IsNullOrWhiteSpace(named) ? Known[0] : Find(named)
                ?? throw new InvalidOperationException($"{RunVariable} is '{named}', which is not a state engine: use postgres, mssql or sqlite.");
        }
    }

    /// <summary>The id (<see cref="StateEngineIds"/>) of the run's engine.</summary>
    public static string Run => RunEngine.Id;

    /// <summary>
    /// The engine <paramref name="engine"/> names: an id of <see cref="StateEngineIds"/>, a settings name (<c>postgres</c>, <c>mssql</c>,
    /// <c>sqlite</c>), an older server (<c>postgres16</c>, <c>mssql2022</c>) or <see cref="AnyServer"/>; null is the run's engine.
    /// </summary>
    public static ITestStateEngine For(string? engine)
    {
        if (engine is null) return RunEngine;
        if (engine == AnyServer)
        {
            var run = RunEngine;
            if (run.IsServer) return run;
            return Known.Take(2).FirstOrDefault(e => e.Unavailable() is null) ?? Known[0];
        }

        return Find(engine) ?? throw new ArgumentException(
            $"'{engine}' is not a state engine a test database is made on: use postgres, mssql, sqlite, postgres16, mssql2022 or {AnyServer}.", nameof(engine));
    }

    /// <summary>Whether a database can be made on <paramref name="engine"/> (as <see cref="For"/> takes it) here, for a test that covers every engine that is up.</summary>
    public static bool Available(string? engine) => For(engine).Unavailable() is null;

    /// <summary>Whether <paramref name="engine"/> (as <see cref="For"/> takes it) is a server engine.</summary>
    public static bool IsServer(string? engine) => For(engine).IsServer;

    private static ITestStateEngine? Find(string engine)
    {
        var name = engine.Trim();
        var alias = name.ToLowerInvariant() switch
        {
            "postgresql" => "postgres",
            "sqlserver" or "sql-server" => "mssql",
            var other => other,
        };
        return Known.FirstOrDefault(e => string.Equals(e.Name, alias, StringComparison.Ordinal))
            ?? Known.Take(3).FirstOrDefault(e => string.Equals(e.Id, name, StringComparison.OrdinalIgnoreCase));
    }
}
