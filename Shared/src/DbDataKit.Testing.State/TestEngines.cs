using Xunit;

namespace DbDataKit.Testing.State;

/// <summary>
/// The state engines tests run on (<see cref="TestStateEngines"/>), with the theory data of an xunit v3 suite. A test names an engine only when it
/// is about the engine: a theory over <see cref="All"/> or <see cref="Servers"/>, <see cref="Sqlite"/> for a local, single-process use,
/// <see cref="AnyServer"/> for behaviour a file cannot have. Every other test takes the run's engine, <see cref="RunVariable"/> (<c>postgres</c>
/// when it is not set).
/// </summary>
public static class TestEngines
{
    /// <inheritdoc cref="TestStateEngines.RunVariable"/>
    public const string RunVariable = TestStateEngines.RunVariable;

    /// <inheritdoc cref="TestStateEngines.RequireVariable"/>
    public const string RequireVariable = TestStateEngines.RequireVariable;

    public const string Postgres = TestStateEngines.Postgres;

    public const string SqlServer = TestStateEngines.SqlServer;

    public const string Sqlite = TestStateEngines.Sqlite;

    /// <inheritdoc cref="TestStateEngines.AnyServer"/>
    public const string AnyServer = TestStateEngines.AnyServer;

    /// <inheritdoc cref="TestStateEngines.AllIds"/>
    public static IReadOnlyList<string> AllIds => TestStateEngines.AllIds;

    /// <inheritdoc cref="TestStateEngines.ServerIds"/>
    public static IReadOnlyList<string> ServerIds => TestStateEngines.ServerIds;

    /// <inheritdoc cref="TestStateEngines.OlderServerNames"/>
    public static IReadOnlyList<string> OlderServerNames => TestStateEngines.OlderServerNames;

    /// <summary>
    /// The three engines, for a theory about the engines (the state library's own tests, migrations, conformance), named as
    /// <c>[MemberData(nameof(TestEngines.All), MemberType = typeof(TestEngines))]</c>. A test class's own property builds its theory data from
    /// <see cref="AllIds"/> (<c>[.. TestEngines.AllIds]</c>) rather than returning this one.
    /// </summary>
    public static TheoryData<string> All => [.. AllIds];

    /// <summary>The server engines, for a theory about what a server does and a file cannot (a group of instances, a second login).</summary>
    public static TheoryData<string> Servers => [.. ServerIds];

    /// <summary>The previous release of each server engine, which the state layer still supports: SQL Server 2022 and PostgreSQL 16.</summary>
    public static TheoryData<string> OlderServers => [.. OlderServerNames];

    /// <summary>
    /// The server engines as a settings file and a command line name them (<c>postgres</c>, <c>sqlserver</c>), for a theory whose test writes the
    /// engine into a product's settings or passes it to a command (<c>state move --to-engine</c>).
    /// </summary>
    public static TheoryData<string> ServerNames => [.. TestStateEngines.ServerSettingNames];

    /// <inheritdoc cref="TestStateEngines.RunEngine"/>
    public static ITestStateEngine RunEngine => TestStateEngines.RunEngine;

    /// <inheritdoc cref="TestStateEngines.Run"/>
    public static string Run => TestStateEngines.Run;

    /// <inheritdoc cref="TestStateEngines.For"/>
    public static ITestStateEngine For(string? engine) => TestStateEngines.For(engine);

    /// <inheritdoc cref="TestStateEngines.Available"/>
    public static bool Available(string? engine) => TestStateEngines.Available(engine);

    /// <inheritdoc cref="TestStateEngines.IsServer"/>
    public static bool IsServer(string? engine) => TestStateEngines.IsServer(engine);
}
